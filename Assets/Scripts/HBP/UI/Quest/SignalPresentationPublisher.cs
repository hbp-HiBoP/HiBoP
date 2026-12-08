using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using HBP.Data.Module3D;
using HBP.Sync;
using HBP.Sync.Scene;
using HBP.Transfer.Scene;
using HBP.Transfer.Transport;
using HBP.UI.Informations;

namespace HBP.Quest.Desktop
{
    /// <summary>One demand-driven publisher per authenticated scene connection.</summary>
    internal sealed class SignalPresentationPublisher : IDisposable
    {
        private readonly Base3DScene scene;
        private readonly PreparedSceneIdentity identity;
        private readonly PersistentTransport transport;
        private readonly Func<bool> ready;
        private readonly CancellationTokenSource lifetime = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> acknowledgements = new();
        private readonly HashSet<string> knownKeys = new(StringComparer.Ordinal);
        private readonly Task runner;
        private SignalPresentationCapture capture = new();
        private Guid generation;
        private string selectedSiteId;
        private long sent = -1;
        private bool advertised;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private long signalsRequestStart, signalsSenderTicks, signalsWaitTicks;
        private int signalsOperations;
#endif

        internal SignalPresentationPublisher(Base3DScene scene, PreparedSceneIdentity identity, PersistentTransport transport, Func<bool> ready)
        {
            this.scene = scene;
            this.identity = identity;
            this.transport = transport;
            this.ready = ready;
            runner = RunAsync(lifetime.Token);
        }

        internal void Receive(SignalMessage message)
        {
            if (message.Kind == SignalMessageKind.Acknowledge)
            {
                if (Guid.TryParse(message.Key, out Guid id) && acknowledgements.TryRemove(id, out var completion))
                {
                    if (message.Total == 0) completion.TrySetResult(true);
                    else completion.TrySetException(new IOException("Quest rejected the signal presentation. Retry from the window."));
                }

                return;
            }

            if (message.Kind == SignalMessageKind.Request)
            {
                ResetSelection(message.Generation, message.Key);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                signalsRequestStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            }
            else if (message.Kind == SignalMessageKind.Unsubscribe && message.Generation == generation)
            {
                ResetSelection(Guid.Empty, null);
            }
        }

        private void ResetSelection(Guid current, string siteId)
        {
            generation = current;
            selectedSiteId = siteId;
            sent = -1;
            knownKeys.Clear();
            capture = new();
        }

        private async Task RunAsync(CancellationToken stop)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, stop);
                    if (transport.State != PersistentTransportState.Connected)
                    {
                        if (generation != Guid.Empty) ResetSelection(Guid.Empty, null);
                        advertised = false;
                        continue;
                    }

                    if (!ready()) continue;
                    if (!advertised)
                    {
                        var capability = new SceneAction(identity.SceneId, identity.IncarnationId, SceneActionKind.Result, column: SignalWire.Capability);
                        advertised = transport.EnqueueSessionControl(capability.Encode(), DeliveryReliability.Reliable).Accepted;
                    }

                    // The request is a read, and can arrive before the selection mutation.
                    if (generation == Guid.Empty || !MatchesSelection()) continue;
                    var wrapper = InformationPresentation.Find(scene);
                    if (wrapper == null) continue;
                    wrapper.FlushPresentation();
                    if (wrapper.Presentation.Revision == sent) continue;
                    Guid current = generation;
                    long revision = wrapper.Presentation.Revision;
                    try
                    {
                        await SendSnapshotAsync(wrapper, current, revision, stop);
                        CheckCurrent(current, revision, wrapper);
                        sent = revision;
                    }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                    {
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        await UniTask.SwitchToMainThread(stop);
                        if (generation != current) continue;
                        sent = revision;
                        knownKeys.Clear();
                        capture = new();
                        transport.EnqueueSessionControl(SignalWire.Encode(new SignalMessage { Kind = SignalMessageKind.Error, Generation = current, Revision = revision, Key = ErrorText(error) }), DeliveryReliability.Reliable);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            catch (ObjectDisposedException) when (stop.IsCancellationRequested)
            {
            }
        }

        private bool MatchesSelection() => string.Equals(selectedSiteId, scene.SelectedSite?.Information.FullID ?? "", StringComparison.Ordinal);

        private async Task SendSnapshotAsync(InformationsWrapper wrapper, Guid current, long revision, CancellationToken stop)
        {
            CheckCurrent(current, revision, wrapper);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            long captureStart = System.Diagnostics.Stopwatch.GetTimestamp();
            signalsSenderTicks = signalsWaitTicks = 0;
            signalsOperations = 0;
#endif
            var snapshot = capture.Capture(wrapper);
            string[] required = SignalPresentationBuffer.Required(snapshot).ToArray();
            byte[] manifest = SignalSnapshotCodec.Encode(snapshot);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            long captureTicks = System.Diagnostics.Stopwatch.GetTimestamp() - captureStart;
            long sampleBytes = required.Where(key => !knownKeys.Contains(key)).Sum(key => (long)capture.Resources[key].Length);
#endif
            await SendAsync(new SignalMessage { Kind = SignalMessageKind.Begin, Generation = current, Revision = revision, Key = sent < 0 ? "content" : "settings", Body = manifest }, stop);
            if (generation != current) throw new OperationCanceledException();
            // Quest prunes resources when it accepts the manifest, even if this revision is later superseded.
            knownKeys.IntersectWith(required);
            var batch = new List<KeyValuePair<string, byte[]>>();
            int batchBytes = sizeof(int);
            foreach (string key in required)
            {
                if (knownKeys.Contains(key)) continue;
                byte[] resource = capture.Resources[key];
                int entryBytes = SignalWire.BatchEntryHeaderBytes + resource.Length;
                if (batch.Count > 0 && entryBytes > SignalWire.PartBytes - batchBytes)
                {
                    await SendResourceBatchAsync(wrapper, current, revision, batch, batchBytes, stop);
                    batch.Clear();
                    batchBytes = sizeof(int);
                }

                if (entryBytes <= SignalWire.PartBytes - batchBytes)
                {
                    batch.Add(new KeyValuePair<string, byte[]>(key, resource));
                    batchBytes += entryBytes;
                    continue;
                }

                for (int offset = 0; offset < resource.Length; offset += SignalWire.PartBytes)
                {
                    CheckCurrent(current, revision, wrapper);
                    int count = Math.Min(SignalWire.PartBytes, resource.Length - offset);
                    var bytes = new byte[count];
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    long copyStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                    Buffer.BlockCopy(resource, offset, bytes, 0, count);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    signalsSenderTicks += System.Diagnostics.Stopwatch.GetTimestamp() - copyStart;
#endif
                    await SendAsync(new SignalMessage { Kind = SignalMessageKind.Resource, Generation = current, Revision = revision, Key = key, Offset = offset, Total = resource.Length, Body = bytes }, stop);
                }

                if (generation != current) throw new OperationCanceledException();
                knownKeys.Add(key);
            }

            if (batch.Count > 0) await SendResourceBatchAsync(wrapper, current, revision, batch, batchBytes, stop);
            CheckCurrent(current, revision, wrapper);
            await SendAsync(new SignalMessage { Kind = SignalMessageKind.Commit, Generation = current, Revision = revision }, stop);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (generation == current && wrapper.Presentation.Revision == revision)
            {
                var presentation = wrapper.Presentation;
                var modelEnd = presentation.SignalsModelEnd;
                var modelStart = presentation.SignalsModelStart;
                UnityEngine.Debug.Log(FormattableString.Invariant($"HIBOP_SIGNALS_PHASE gen={current:N} rev={revision} part=All host=desktop since_request_to_capture_ms={TimingMilliseconds(captureStart - signalsRequestStart):F2} model_start_from_request_ms={TimingMilliseconds(modelStart - signalsRequestStart):F2} model_ms={TimingMilliseconds(modelEnd - modelStart):F2} capture_ms={TimingMilliseconds(captureTicks):F2} sender_ms={TimingMilliseconds(signalsSenderTicks):F2} ack_wait_ms={TimingMilliseconds(signalsWaitTicks):F2} operations={signalsOperations} sample_bytes={sampleBytes}"));
            }
#endif
        }

        private async Task SendResourceBatchAsync(InformationsWrapper wrapper, Guid current, long revision, List<KeyValuePair<string, byte[]>> batch, int batchBytes, CancellationToken stop)
        {
            CheckCurrent(current, revision, wrapper);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            long encodeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            byte[] body = SignalWire.EncodeResourceBatch(batch, batchBytes);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            signalsSenderTicks += System.Diagnostics.Stopwatch.GetTimestamp() - encodeStart;
#endif
            await SendAsync(new SignalMessage { Kind = SignalMessageKind.ResourceBatch, Generation = current, Revision = revision, Body = body }, stop);
            if (generation != current) throw new OperationCanceledException();
            foreach (var entry in batch) knownKeys.Add(entry.Key);
        }

        private static string ErrorText(Exception error) => error.Message.Length > 1000 ? error.Message.Substring(0, 1000) : error.Message;

        private void CheckCurrent(Guid current, long revision, InformationsWrapper wrapper)
        {
            if (generation != current || !MatchesSelection() || !ready()) throw new OperationCanceledException();
            wrapper.FlushPresentation();
            if (wrapper.Presentation.Revision != revision) throw new OperationCanceledException();
        }

        private async Task SendAsync(SignalMessage message, CancellationToken stop)
        {
            var operation = new OperationId(Guid.NewGuid());
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            acknowledgements[operation.Value] = completion;
            try
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                long encodeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                byte[] body = SignalWire.Encode(message);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                signalsSenderTicks += System.Diagnostics.Stopwatch.GetTimestamp() - encodeStart;
#endif
                while (true)
                {
                    stop.ThrowIfCancellationRequested();
                    if (generation != message.Generation) throw new OperationCanceledException();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    long enqueueStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                    var queued = transport.EnqueueSceneOperation(body, ScheduleDescriptor.ForPresentation(identity.SceneId, identity.IncarnationId), bodySchema: SignalWire.BodySchema, operationId: operation);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    signalsSenderTicks += System.Diagnostics.Stopwatch.GetTimestamp() - enqueueStart;
#endif
                    if (queued.Accepted) break;
                    if (queued.Disposition != EnqueueDisposition.Backpressured) throw new IOException("Signals transport unavailable.");
                    await Task.Delay(10, stop);
                }

                // A superseded operation already admitted by the transport must finish reassembly.
                // Its acknowledgement still retires it before we send the newest request.
                using var cancellation = stop.Register(() => completion.TrySetCanceled());
                var timeout = Task.Delay(TimeSpan.FromSeconds(10), stop);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                long waitStart = System.Diagnostics.Stopwatch.GetTimestamp();
                signalsOperations++;
#endif
                if (await Task.WhenAny(completion.Task, timeout) != completion.Task) throw new IOException("Signals response timed out. Retry from the window.");
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                signalsWaitTicks += System.Diagnostics.Stopwatch.GetTimestamp() - waitStart;
#endif
                await UniTask.SwitchToMainThread(stop);
                await completion.Task;
            }
            finally
            {
                acknowledgements.TryRemove(operation.Value, out _);
            }
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static double TimingMilliseconds(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
#endif

        public void Dispose()
        {
            lifetime.Cancel();
            foreach (var completion in acknowledgements.Values) completion.TrySetCanceled();
            acknowledgements.Clear();
            ResetSelection(Guid.Empty, null);
        }
    }
}
