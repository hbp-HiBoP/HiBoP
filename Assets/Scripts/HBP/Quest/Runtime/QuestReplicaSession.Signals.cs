using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using HBP.Sync;
using HBP.Sync.Scene;
using HBP.Transfer.Transport;

namespace HBP.Quest
{
    internal sealed partial class QuestReplicaSession
    {
        private readonly SignalBulkReceiver signalBulk = new();
        private readonly object signalBulkGate = new();
        private bool signalBulkClosed;
        internal bool SupportsSignals { get; private set; }
        internal SignalPresentationBuffer Signals { get; private set; }
        internal string SignalsError { get; private set; }
#if DEVELOPMENT_BUILD && UNITY_ANDROID
        private Guid signalTimingOperation;
        private long signalTimingRequest, signalTimingOperationStart, signalTimingPartStart;
        private long signalTimingOperationWait, signalTimingOperationWork, signalTimingOperationBytes;
        private long signalTimingPartWait, signalTimingPartWork, signalTimingPartBytes;
        private int signalTimingOperationFragments, signalTimingPartFragments, signalTimingPartOperations;
        private SignalPresentationPart signalTimingPart;
#endif

        internal SignalPresentationBuffer OpenSignals(long budget)
        {
            CloseSignals();
            SignalsError = null;
            Signals = new SignalPresentationBuffer(Guid.NewGuid(), budget);
            if (!SendSignalsRequest(m_Scene.SelectedSite))
            {
                Signals.ClearData();
                Signals = null;
                throw new IOException("Signals connection is not ready.");
            }

            m_Scene.OnSelectSite.AddListener(OnSignalsSelection);
            return Signals;
        }

        private bool SendSignalsRequest(HBP.Core.Object3D.Site site)
        {
#if DEVELOPMENT_BUILD && UNITY_ANDROID
            signalTimingRequest = System.Diagnostics.Stopwatch.GetTimestamp();
            ResetSignalTimingPart();
#endif
            return m_Transport.EnqueueSessionControl(SignalWire.Encode(new SignalMessage
            {
                Kind = SignalMessageKind.Request,
                Generation = Signals.Generation,
                Key = site ? site.Information.FullID : ""
            }), DeliveryReliability.Reliable).Accepted;
        }

        private void OnSignalsSelection(HBP.Core.Object3D.Site site)
        {
            if (Signals == null) return;
            SignalsError = null;
            Signals.StartSelection(Guid.NewGuid());
            try
            {
                if (!SendSignalsRequest(site)) SignalsError = "Signals connection is not ready.";
            }
            catch (Exception error) when (error is InvalidOperationException || error is InvalidDataException)
            {
                SignalsError = error.Message;
            }
        }

        internal void CloseSignals()
        {
            if (Signals != null)
            {
                if (m_Scene) m_Scene.OnSelectSite.RemoveListener(OnSignalsSelection);
                if (!m_Disposed && m_Transport.State == PersistentTransportState.Connected)
                    m_Transport.EnqueueSessionControl(SignalWire.Encode(new SignalMessage { Kind = SignalMessageKind.Unsubscribe, Generation = Signals.Generation }), DeliveryReliability.Reliable);
                Signals.ClearData();
                Signals = null;
            }

            if (m_Disposed)
            {
                lock (signalBulkGate)
                {
                    signalBulkClosed = true;
                    signalBulk.Clear();
                }
            }
        }

        private async Task ProcessSignalRecordAsync(TransportRecord record, CancellationToken stop)
        {
            ValidateScope(record);
#if DEVELOPMENT_BUILD && UNITY_ANDROID
            long queued = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            if (PlayerLoopHelper.IsMainThread) await UniTask.SwitchToThreadPool();
            stop.ThrowIfCancellationRequested();
            TransportRecord completed = null;
            SignalMessage message = null;
            bool succeeded = true;
            try
            {
#if DEVELOPMENT_BUILD && UNITY_ANDROID
                long onWorker = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                // Drain already-admitted operations even if the window or selection changed.
                byte[] bytes;
                lock (signalBulkGate)
                {
                    if (signalBulkClosed) return;
                    signalBulk.TryReceive(record, out bytes, out completed);
                }

                if (bytes != null) message = SignalWire.Decode(bytes);
#if DEVELOPMENT_BUILD && UNITY_ANDROID
                AccumulateSignalTiming(record, queued, onWorker);
#endif
                if (message == null) return;

                // Once reassembly consumes the last fragment, finish handling the operation
                // even if the socket token is cancelled during the hop.
#if DEVELOPMENT_BUILD && UNITY_ANDROID
                long awaitingMain = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                await UniTask.SwitchToMainThread(CancellationToken.None);
                if (m_Disposed) return;
#if DEVELOPMENT_BUILD && UNITY_ANDROID
                RecordSignalTiming(message, awaitingMain);
#endif
                Signals?.Receive(message);
            }
            catch (Exception error) when (error is InvalidDataException || error is EndOfStreamException || error is OverflowException || error is ArgumentException)
            {
                await UniTask.SwitchToMainThread(CancellationToken.None);
                if (m_Disposed) return;
                succeeded = false;
                if (Signals != null && (message == null || message.Generation == Signals.Generation))
                {
                    if (message == null || !Signals.DiscardRejectedPart())
                    {
                        SignalsError = error.Message;
                        Signals.ClearData();
                    }
                }

                if (completed == null)
                {
                    TransportRecord[] abandonedRecords;
                    lock (signalBulkGate) abandonedRecords = signalBulk.Clear();
                    bool rejected = false;
                    foreach (var abandoned in abandonedRecords)
                    {
                        AcknowledgeSignalRecord(abandoned, Signals?.Generation ?? abandoned.MessageId.Value, false);
                        if (abandoned.MessageId.Equals(record.MessageId)) rejected = true;
                    }

                    if (!rejected && record.OriginSequence > 0)
                        AcknowledgeSignalRecord(record, Signals?.Generation ?? record.MessageId.Value, false);
                }
            }
            finally
            {
                if (completed != null)
                {
                    await UniTask.SwitchToMainThread(CancellationToken.None);
                    if (!m_Disposed)
                    {
                        Guid generation = message?.Generation ?? Signals?.Generation ?? completed.MessageId.Value;
                        AcknowledgeSignalRecord(completed, generation, succeeded);
                    }
                }
            }
        }

        private void AcknowledgeSignalRecord(TransportRecord record, Guid generation, bool succeeded)
        {
            CompleteApplicationRecord(record);
            m_Transport.EnqueueSessionControl(SignalWire.Encode(new SignalMessage { Kind = SignalMessageKind.Acknowledge, Generation = generation, Key = record.MessageId.Value.ToString("N"), Total = succeeded ? 0 : 1 }), DeliveryReliability.Reliable);
        }

#if DEVELOPMENT_BUILD && UNITY_ANDROID
        private void ResetSignalTimingPart()
        {
            signalTimingPartStart = signalTimingPartWait = signalTimingPartWork = signalTimingPartBytes = 0;
            signalTimingPartFragments = signalTimingPartOperations = 0;
        }

        // A sender delivers one Signals operation at a time for this measurement.
        private void AccumulateSignalTiming(TransportRecord record, long queued, long onWorker)
        {
            long decoded = System.Diagnostics.Stopwatch.GetTimestamp();
            if (signalTimingOperation != record.MessageId.Value)
            {
                signalTimingOperation = record.MessageId.Value;
                signalTimingOperationStart = queued;
                signalTimingOperationWait = signalTimingOperationWork = signalTimingOperationBytes = 0;
                signalTimingOperationFragments = 0;
            }

            signalTimingOperationWork += decoded - onWorker;
            signalTimingOperationBytes += record.PayloadLength;
            if (record.ChunkIndex.HasValue) signalTimingOperationFragments++;
        }

        private void RecordSignalTiming(SignalMessage message, long awaitingMain)
        {
            long dispatched = System.Diagnostics.Stopwatch.GetTimestamp();
            signalTimingOperationWait += dispatched - awaitingMain;
            if (Signals?.Generation != message.Generation) return;

            if (message.Kind == SignalMessageKind.Begin)
            {
                ResetSignalTimingPart();
                signalTimingPart = (SignalPresentationPart)message.Offset;
                signalTimingPartStart = signalTimingOperationStart;
            }

            signalTimingPartWait += signalTimingOperationWait;
            signalTimingPartWork += signalTimingOperationWork;
            signalTimingPartBytes += signalTimingOperationBytes;
            signalTimingPartFragments += signalTimingOperationFragments;
            signalTimingPartOperations++;
            if (message.Kind != SignalMessageKind.Commit || signalTimingPartStart == 0) return;

            UnityEngine.Debug.Log(FormattableString.Invariant($"HIBOP_SIGNALS_PHASE gen={message.Generation:N} rev={message.Revision} part={signalTimingPart} host=quest request_to_first_ms={SignalTimingMs(signalTimingPartStart - signalTimingRequest):F2} arrival_span_ms={SignalTimingMs(dispatched - signalTimingPartStart):F2} main_wait_ms={SignalTimingMs(signalTimingPartWait):F2} reassembly_ms={SignalTimingMs(signalTimingPartWork):F2} fragments={signalTimingPartFragments} operations={signalTimingPartOperations} record_bytes={signalTimingPartBytes}"));
            ResetSignalTimingPart();
        }

        private static double SignalTimingMs(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
#endif
    }
}
