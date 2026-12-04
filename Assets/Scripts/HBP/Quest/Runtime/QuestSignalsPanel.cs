using System;
using System.Linq;
using HBP.Data.Module3D;
using HBP.Sync;
using UnityEngine;
using UnityEngine.UI;


namespace HBP.Quest

{
    public sealed class QuestSignalsPanel : MonoBehaviour

    {
        [SerializeField] private QuestAnatomyView view;

        [SerializeField] private QuestAnatomySession session;

        [SerializeField] private QuestWindow window;

        [SerializeField] private Text status;

        [SerializeField] private QuestSignalGraphView graph;

        [SerializeField] private QuestSignalMatrixGrid matrixGrid;

        [SerializeField] private CanvasGroup signalsBody;

        [SerializeField] private Button retry;

        [SerializeField, Range(16, 128)] private int memoryBudgetMiB = 128;

        private QuestReplicaSession replica;

        private Base3DScene scene;

        private SignalPresentationBuffer buffer;

        private SignalSnapshot displayed;

        private string failure;


        private float responseDeadline;
        private bool receiving;

        private float capabilityDeadline;

#if DEVELOPMENT_BUILD && UNITY_ANDROID
        private string timedSite;
        private int timedClick;
        private double clickStarted;
        private SignalPresentationPart timedParts;
        private double pendingReady, pendingMatrixBindMs, pendingGraphBindMs;
#endif

        private void Awake()

        {
            retry.onClick.AddListener(() =>
            {
                Unbind();
                failure = null;
            });

            window.OnChanged.AddListener(OnWindowChanged);

#if DEVELOPMENT_BUILD && UNITY_ANDROID
            QuestSiteSelection.OnSelectingSiteForTiming.AddListener(OnSelectingSiteForTiming);
#endif
            SetStatus("Connect to Desktop to view signals.");
        }

        private void OnWindowChanged(QuestWindow value)
        {
            if (!value.IsOpen)
            {
                Unbind();
                failure = null;
            }
        }

        private void Update()

        {
            if (!window.IsOpen) return;

            var selected = view != null ? view.Scene : null;

            var available = selected != null && session != null ? session.SignalsReplica(selected) : null;

            if (scene != selected || replica != available)

            {
                Unbind();
                scene = selected;
                failure = null;

                if (available != null)

                {
                    try

                    {
                        replica = available;

                        capabilityDeadline = Time.unscaledTime + 5;

                        if (!replica.SupportsSignals)
                        {
                            SetStatus("Waiting for Desktop…");
                            return;
                        }

                        buffer = replica.OpenSignals(memoryBudgetMiB * 1024L * 1024);
                        receiving = true;
                        responseDeadline = Time.unscaledTime + 15;

                        buffer.Progress += OnProgress;
                        buffer.Loading += OnLoading;
                        buffer.Published += Publish;
                        buffer.Failed += Fail;
                        buffer.PartFailed += OnPartFailed;

                        SetStatus("Receiving signals…");
                    }

                    catch (Exception error)
                    {
                        Fail(error.Message);
                    }
                }
            }

            if (available != null && buffer == null && failure == null)

            {
                if (available.SupportsSignals)
                {
                    replica = null;
                    return;
                }

                if (Time.unscaledTime > capabilityDeadline) Fail("Update Desktop and Quest to use Signals. The scene connection remains available.");
            }

            if (buffer != null && receiving && failure == null && Time.unscaledTime > responseDeadline) Fail("Signals transfer timed out. Retry from this window.");

            if (available == null) SetStatus("Connect to Desktop to view signals.");

            if (replica?.SignalsError != null && failure == null) Fail(replica.SignalsError);

            retry.gameObject.SetActive(failure != null && available != null);

            UpdateCursor();
        }

        private void OnProgress() => responseDeadline = Time.unscaledTime + 15;

        private void OnLoading(bool content)

        {
            receiving = true;
            failure = null;
            responseDeadline = Time.unscaledTime + 15;

            if (content) ClearVisuals();

            SetStatus(content ? "Receiving signals…" : "Updating signals…");
        }

        private void Publish(SignalSnapshot snapshot)

        {
            if (!buffer.IsComplete) return;
            SetSignalsVisible(false);
#if DEVELOPMENT_BUILD && UNITY_ANDROID
            double ready = Time.realtimeSinceStartupAsDouble;
            double matrixBound, graphBound;
#endif
            try
            {
                if (!ReferenceEquals(displayed?.Matrices, snapshot.Matrices))
                    matrixGrid.Bind(snapshot, buffer.Resources);
#if DEVELOPMENT_BUILD && UNITY_ANDROID
                matrixBound = Time.realtimeSinceStartupAsDouble;
#endif
                if (!ReferenceEquals(displayed?.Graphs, snapshot.Graphs))
                    graph.Bind(snapshot.Graphs.Length == 0 ? null : snapshot.Graphs[snapshot.ActiveGraph], buffer.Resources);
#if DEVELOPMENT_BUILD && UNITY_ANDROID
                graphBound = Time.realtimeSinceStartupAsDouble;
#endif
            }
            catch (Exception error) when (error is ArgumentException || error is System.IO.InvalidDataException || error is OverflowException)
            {
                ClearVisuals();
                OnPartFailed(error.Message);
                throw;
            }

            displayed = snapshot;
#if DEVELOPMENT_BUILD && UNITY_ANDROID
            pendingReady = ready;
            pendingMatrixBindMs = (matrixBound - ready) * 1000;
            pendingGraphBindMs = (graphBound - matrixBound) * 1000;
#endif
            UpdateReceptionStatus();
            StartCoroutine(RevealSignals(snapshot));
        }

        private System.Collections.IEnumerator RevealSignals(SignalSnapshot snapshot)
        {
            // Keep layout and graphics active while both new panes spend a frame hidden.
            yield return null;
            if (!ReferenceEquals(displayed, snapshot) || !window.IsOpen) yield break;
            SetSignalsVisible(true);
            Canvas.ForceUpdateCanvases();
#if DEVELOPMENT_BUILD && UNITY_ANDROID
            ScheduleTiming(snapshot, pendingReady, pendingMatrixBindMs, pendingGraphBindMs);
#endif
        }

        private void SetSignalsVisible(bool visible)
        {
            if (signalsBody == null) return;
            signalsBody.alpha = visible ? 1 : 0;
            signalsBody.interactable = visible;
            signalsBody.blocksRaycasts = visible;
        }

#if DEVELOPMENT_BUILD && UNITY_ANDROID
        private void OnSelectingSiteForTiming(Base3DScene source, HBP.Core.Object3D.Site site)
        {
            if (!window.IsOpen || buffer == null || scene != source || scene.SelectedSite?.Information.FullID == site.Information.FullID) return;
            timedSite = site.Information.FullID;
            timedParts = SignalPresentationPart.All;
            timedClick++;
            Debug.Log($"HIBOP_SIGNALS_TIMING click={timedClick} event=selection");
            clickStarted = Time.realtimeSinceStartupAsDouble;
        }

        private void ScheduleTiming(SignalSnapshot snapshot, double ready, double matrixBindMs, double graphBindMs)
        {
            if (timedSite == null || scene?.SelectedSite?.Information.FullID != timedSite) return;
            bool matrix = (timedParts & SignalPresentationPart.Matrix) == 0 && snapshot.Matrices.Any(row => row.Cells.Any(cell => cell.Resource.Length != 0));
            bool graphReady = (timedParts & SignalPresentationPart.Graph) == 0 && SignalPresentationBuffer.Curves(snapshot).Any(curve => curve.Enabled && curve.Resource.Length != 0);
            if (!matrix && !graphReady) return;
            if (matrix) timedParts |= SignalPresentationPart.Matrix;
            if (graphReady) timedParts |= SignalPresentationPart.Graph;
            StartCoroutine(RecordTimingAtEndOfFrame(timedClick, buffer.Generation, snapshot.Revision, matrix, graphReady, ready, matrixBindMs, graphBindMs));
        }

        private System.Collections.IEnumerator RecordTimingAtEndOfFrame(int click, Guid generation, long revision, bool matrix, bool graphReady, double ready, double matrixBindMs, double graphBindMs)
        {
            yield return new WaitForEndOfFrame();
            if (click != timedClick || buffer?.Generation != generation || displayed?.Revision != revision || scene?.SelectedSite?.Information.FullID != timedSite || !window.IsOpen) yield break;
            double frameTime = Time.realtimeSinceStartupAsDouble;
            if (matrix) Log(SignalPresentationPart.Matrix, matrixBindMs);
            if (graphReady) Log(SignalPresentationPart.Graph, graphBindMs);

            void Log(SignalPresentationPart part, double bindMs)
            {
                Debug.Log(FormattableString.Invariant($"HIBOP_SIGNALS_TIMING click={click} event={part} gen={generation:N} rev={revision} ms={(frameTime - clickStarted) * 1000:F1} ready_ms={(ready - clickStarted) * 1000:F2} bind_ms={bindMs:F2} render_ms={(frameTime - ready) * 1000:F2} frame={Time.frameCount}"));
            }
        }
#endif

        private void OnPartFailed(string message)
        {
            failure = message;
            UpdateReceptionStatus();
        }

        private void UpdateReceptionStatus()
        {
            receiving = !buffer.IsComplete && failure == null;
            if (failure != null) SetStatus(failure);
            else if (receiving) SetStatus("Receiving signals…");
            else SetStatus(displayed.Graphs.Length == 0 && displayed.Matrices.Length == 0 ? "No signals for the displayed sites." : "");
        }

        private void UpdateCursor()

        {
            bool visible = false;
            float currentTime = 0;

            if (displayed != null && displayed.Graphs.Length > 0 && scene != null && scene.HasProjectedActivity)

            {
                var active = displayed.Graphs[displayed.ActiveGraph];

                for (int i = 0; i < active.ColumnIds.Length; i++)

                {
                    var column = scene.Columns.FirstOrDefault(c => c.ColumnData.ID == active.ColumnIds[i]) as Column3DDynamic;

                    if (column == null || !column.IsSelected || column.IsMinimized) continue;

                    var sub = column.Timeline.SubTimelinesBySubBloc.FirstOrDefault(pair => pair.Key.ID == active.SubBlocIds[i]);

                    if (sub.Key == null || sub.Value != column.Timeline.CurrentSubtimeline) continue;

                    float time = column.Timeline.CurrentSubtimeline.GetLocalTime(column.Timeline.CurrentIndex);

                    float x = (time - active.XMin) / Mathf.Max(.0001f, active.XMax - active.XMin);

                    currentTime = time;
                    visible = x >= 0 && x <= 1;
                    break;
                }
            }

            graph.SetTime(currentTime, visible);
        }

        private void SetStatus(string message)
        {
            status.text = message;
            status.transform.parent.gameObject.SetActive(message.Length > 0);
        }

        private void Fail(string message)
        {
            receiving = false;
            failure = message;
            ClearVisuals();
            buffer?.ClearData();
            SetStatus(message);
        }

        private void ClearVisuals()

        {
            displayed = null;
            if (graph != null) graph.Clear();
            if (matrixGrid != null) matrixGrid.Clear();
            SetSignalsVisible(true);
        }

        private void Unbind()

        {
#if DEVELOPMENT_BUILD && UNITY_ANDROID
            timedSite = null;
#endif
            if (buffer != null)
            {
                buffer.Progress -= OnProgress;
                buffer.Loading -= OnLoading;
                buffer.Published -= Publish;
                buffer.Failed -= Fail;
                buffer.PartFailed -= OnPartFailed;
            }

            replica?.CloseSignals();
            buffer?.ClearData();
            replica = null;
            buffer = null;
            scene = null;
            ClearVisuals();
        }

        private void OnDestroy()
        {
#if DEVELOPMENT_BUILD && UNITY_ANDROID
            QuestSiteSelection.OnSelectingSiteForTiming.RemoveListener(OnSelectingSiteForTiming);
#endif
            Unbind();
            if (window != null) window.OnChanged.RemoveListener(OnWindowChanged);
        }
    }
}
