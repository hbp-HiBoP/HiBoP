using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using HBP.Core.Data;
using HBP.Core.Object3D;
using HBP.Core.Tools;
using HBP.Data.Module3D;
using HBP.Sync;
using HBP.Transfer.Transport;
using Unity.Profiling;
using UnityEngine;
using FMRI = HBP.Core.Object3D.FMRI;

namespace HBP.Transfer.Scene
{
    public static class DesktopSceneCapture
    {
        private static readonly ProfilerMarker CaptureMarker = new("HBP.SceneTransfer.CaptureOwnedSnapshot");

        private static readonly string[] Arguments = Environment.GetCommandLineArgs();

        /// <summary>Entry point for LoadingManager, whose delegate begins on a worker thread.</summary>
        public static async UniTask<SceneDelivery> CaptureForQuestAsync(PairingContext globals, CancellationToken token, Action<float, float, LoadingText> update, Base3DScene sourceScene = null, string transferId = null, long captureGeneration = 0, Action<Base3DScene, string, string> captureBoundary = null, long maximumOwnedSnapshotBytes = long.MaxValue, bool peerSupportsCompactScenes = false, bool peerSupportsGroupedScenes = false)
        {
            await UniTask.SwitchToMainThread(token);
            if (ReferenceEquals(sourceScene, null))
            {
                string error = GetSelectionError();
                if (error != null) throw new InvalidOperationException(error);
            }

            Base3DScene scene = ReferenceEquals(sourceScene, null) ? Module3DMain.SelectedScene : sourceScene;
            if (scene == null || scene.IsClosing) throw new InvalidOperationException("The visualization is unavailable or closing.");
            update(0.05f, 0, new LoadingText("Preparing scene for transfer"));
            var unity = SynchronizationContext.Current;
            bool capturing = true;
            var progress = Cysharp.Threading.Tasks.Progress.Create<string>(message =>
            {
                void Report()
                {
                    if (capturing && !token.IsCancellationRequested) update(0.10f, 0, new LoadingText(message));
                }

                if (PlayerLoopHelper.IsMainThread) Report();
                else unity.Post(_ => Report(), null);
            });
            bool streaming = false;
#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
            streaming = true;
#endif
            bool json = Array.IndexOf(Arguments, "-sceneTransferJson") >= 0;
            bool column = Array.IndexOf(Arguments, "-sceneTransferColumn") >= 0;
            bool recording = Array.IndexOf(Arguments, "-sceneTransferRecording") >= 0;
            bool hasIEEG = scene.Visualization?.Columns?.Any(item => item is IEEGColumn) == true;
            bool compactSignals = streaming && peerSupportsCompactScenes && !json && (hasIEEG || column || recording);
            bool groupedFormat = compactSignals && peerSupportsGroupedScenes && Array.IndexOf(Arguments, "-sceneTransferV5") < 0;
            int format = groupedFormat ? ScenePayload.GroupedBufferFormatVersion : compactSignals ? ScenePayload.CompactSignalFormatVersion : ScenePayload.FormatVersion;
            transferId ??= Guid.NewGuid().ToString("N");
            PairingTiming.Count("source.scene-format", format, transferId);
            PairingTiming.Count("source.scene-recording-blocks", compactSignals && recording ? 1 : 0, transferId);
            var telemetryIdentity = new SyncTelemetryIdentity(transferId, 1, captureGeneration == 0 ? 1 : captureGeneration);
            SceneDelivery delivery;
            try
            {
                delivery = await CaptureDeliveryInstrumentedAsync(scene, transferId, Guid.NewGuid().ToString("N"), 1, globals, token, progress, streaming, telemetryIdentity, captureBoundary, maximumOwnedSnapshotBytes, format, recording);
            }
            finally
            {
                capturing = false;
            }

            update(0.20f, 0, new LoadingText(delivery.IsPreparingResources ? "Encoding scene data" : "Scene ready to send"));
            return delivery;
        }

        public static string GetSelectionError() => !Module3DMain.IsInitialized || Module3DMain.SelectedScene == null ? "Open a visualization to send it to Quest." : Module3DMain.SelectedScene.IsClosing ? "The visualization is closing." : null;

        public static async UniTask PrepareSelectedResourcesAsync(CancellationToken token)
        {
            if (GetSelectionError() != null)
                return;
            var scene = Module3DMain.SelectedScene;
            await scene.CapturePreparedAsync(() => 0, token);
        }

        public static UniTask<SceneDelivery> CaptureDeliverySelectedAsync(string transferId, string sessionId, ulong revision, PairingContext globals, CancellationToken token = default, IProgress<string> progress = null)
        {
            if (!PlayerLoopHelper.IsMainThread)
                throw new InvalidOperationException("Capture must start on Unity's thread.");
            string error = GetSelectionError();
            if (error != null)
                throw new InvalidOperationException(error);
            bool streaming = false;
#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
            streaming = true;
#endif
            return CaptureDeliveryAsync(Module3DMain.SelectedScene, transferId, sessionId, revision, globals, token, progress, streaming);
        }

        public static async UniTask<SceneDelivery> CaptureDeliveryAsync(Base3DScene scene, string transferId, string sessionId, ulong revision, PairingContext globals, CancellationToken token = default, IProgress<string> progress = null, bool streaming = false)
        {
            return await CaptureDeliveryInstrumentedAsync(scene, transferId, sessionId, revision, globals, token, progress, streaming, default, null);
        }

        private static async UniTask<SceneDelivery> CaptureDeliveryInstrumentedAsync(Base3DScene scene, string transferId, string sessionId, ulong revision, PairingContext globals, CancellationToken token, IProgress<string> progress, bool streaming, SyncTelemetryIdentity telemetryIdentity, Action<Base3DScene, string, string> captureBoundary, long maximumOwnedSnapshotBytes = long.MaxValue, int format = ScenePayload.FormatVersion, bool groupSignalsByRecording = false)
        {
            if (!PlayerLoopHelper.IsMainThread)
                throw new InvalidOperationException("Capture must start on Unity's thread.");
            if (scene == null || scene.IsClosing)
                throw new InvalidOperationException("The visualization is unavailable or closing.");
            if (!telemetryIdentity.IsValid) telemetryIdentity = new SyncTelemetryIdentity(transferId, 1, 1);
            SyncTelemetryPoint captureStart = default;
            SyncTelemetryPoint captureEnd = default;
            string folder = Path.Combine(Application.temporaryCachePath, "SceneCapture", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string output = Path.Combine(folder, "visualization.hbscene");
            bool detach = true;
#if UNITY_EDITOR_OSX
            // For a serial publication, write the compact JSON directly. A large token
            // tree can stall even the background network work during a Mono collection.
            detach = streaming || maximumOwnedSnapshotBytes != long.MaxValue;
#endif
            var archive = new SceneArchive(Path.Combine(folder, "resources"), globals: globals, deferResourceWrites: true, cancellationToken: token, timingScope: transferId)
            {
                DetachCapture = detach, MaximumOwnedCaptureBytes = maximumOwnedSnapshotBytes,
                GroupSignalsByRecording = groupSignalsByRecording,
                GroupNumericBuffers = format == ScenePayload.GroupedBufferFormatVersion && Array.IndexOf(Arguments, "-sceneTransferUnbatchedBuffers") < 0
            };


            void Report(string message)
            {
                progress?.Report(message);
            }

            try
            {
                Report("Preparing scene for transfer");
                await UniTask.NextFrame(cancellationToken: token);
                if (!Object3DManager.MNI.IsLoaded)
                    throw new InvalidOperationException("Standard resources are unavailable. Reopen the visualization.");
                // Reference files stay installed on each device. Content differences are user-managed.
                var standardFiles = StandardData.EnumerateMniFiles().ToDictionary(path => path, _ => "", StringComparer.Ordinal);
                captureStart = SyncTelemetry.CapturePoint();
                if (PairingTiming.Enabled) PairingTiming.Count("source.managed-bytes-before-capture", GC.GetTotalMemory(false), transferId);
                var snapshot = await scene.CapturePreparedAsync(() =>
                {
                    using var marker = CaptureMarker.Auto();
                    Report("Preparing scene for transfer");
                    using (PairingTiming.Measure("source.begin-publication-journal", transferId))
                        captureBoundary?.Invoke(scene, transferId, globals.Id);
                    ScenePayload payload;
                    using (PairingTiming.Measure("source.capture-model-and-resources", transferId))
                        payload = Capture(scene, archive, transferId, sessionId, revision, standardFiles);
                    payload.Version = format;
                    // No await across the live graph: metadata and numeric bytes are now owned.
                    DetachedSceneMetadata metadata = null;
                    byte[] encoded = null;
                    long numericBytes = 0;
                    int numericCount = 0;
                    if (detach)
                    {
                        using (PairingTiming.Measure("source.capture-json-tokens", transferId))
                            metadata = archive.CaptureDetachedMetadata(payload);
                        numericBytes = metadata.OwnedNumericBytes;
                        numericCount = metadata.NumericBufferCount;
                    }
                    else
                    {
                        using (PairingTiming.Measure("source.capture-json", transferId))
                            encoded = archive.CaptureMetadata(payload, bytes =>
                            {
                                if (bytes > SceneArchive.MaximumExpandedBytes - numericBytes)
                                    throw new InvalidDataException("Snapshot exceeds its numeric byte budget.");
                                numericBytes += bytes;
                                numericCount++;
                            });
                    }

                    long retained = metadata?.EstimatedRetainedBytes ?? (encoded.LongLength + archive.CapturedResourceBytes);
                    PairingTiming.Count("source.numeric-buffer-bytes", numericBytes, transferId);
                    PairingTiming.Count("source.estimated-owned-snapshot-bytes", retained, transferId);
                    PairingTiming.Count("source.numeric-buffer-count", numericCount, transferId);
                    PairingTiming.Count("source.column-count", payload.Columns.Count, transferId);
                    PairingTiming.Count("source.mesh-count", payload.Meshes.Count, transferId);
                    return (Metadata: metadata, Encoded: encoded, RetainedBytes: retained, Summary: $"{payload.Visualization.Name} | {payload.Columns.Count} columns");
                }, token, stage => PairingTiming.Measure(stage, transferId));
                captureEnd = SyncTelemetry.CapturePoint();
                if (PairingTiming.Enabled) PairingTiming.Count("source.managed-bytes-after-capture", GC.GetTotalMemory(false), transferId);
                token.ThrowIfCancellationRequested();
                Report("Encoding scene data");
                var queued = SyncTelemetry.CapturePoint();
                if (streaming)
                {
                    var streamingDelivery = new SceneDelivery(output, transferId, sessionId, snapshot.Summary, owner =>
                    {
                        using var preparation = PairingTiming.Measure("source.encode-and-resolve-resources", transferId);
                        byte[] metadata;
                        metadata = snapshot.Metadata.Encode(archive);
                        PairingTiming.Count("source.encoded-metadata-bytes", metadata.LongLength, transferId);
                        IReadOnlyList<BlockResource> resources;
                        using (PairingTiming.Measure("source.build-block-resource-list", transferId))
                            resources = archive.CaptureBlockResources(metadata);
                        using (PairingTiming.Measure("source.build-prepared-manifest", transferId))
                            owner.SetPreparedManifest(PreparedSceneManifest.FromMetadata(snapshot.Metadata.Token, transferId));
                        return resources;
                    }, archive.Dispose, token, telemetryIdentity);
                    streamingDelivery.EstimatedOwnedSnapshotBytes = snapshot.RetainedBytes;
                    streamingDelivery.SourceScene = scene;
                    streamingDelivery.SetCaptureTelemetry(captureStart, captureEnd, queued);
                    return streamingDelivery;
                }

                var delivery = await UniTask.RunOnThreadPool(() =>
                {
                    SceneDelivery result = null;
                    try
                    {
                        using var preparation = PairingTiming.Measure("source.encode-and-write-archive", transferId);
                        byte[] metadata = snapshot.Encoded ?? snapshot.Metadata.Encode(archive);
                        using (PairingTiming.Measure("source.write-compressed-archive", transferId))
                            archive.WriteCaptured(metadata, output);
                        token.ThrowIfCancellationRequested();
                        Report("Checking prepared scene");
                        result = new SceneDelivery(output, transferId, sessionId, snapshot.Summary, telemetryIdentity);
                        token.ThrowIfCancellationRequested();
                        return result;
                    }
                    catch
                    {
                        result?.Dispose();
                        throw;
                    }
                    finally
                    {
                        archive.Dispose();
                    }
                });
                delivery.EstimatedOwnedSnapshotBytes = snapshot.RetainedBytes;
                delivery.SourceScene = scene;
                delivery.SetCaptureTelemetry(captureStart, captureEnd, queued);
                return delivery;
            }
            catch
            {
                // Await worker termination before cleanup; large archive cleanup must not block UI.
                await UniTask.RunOnThreadPool(() =>
                {
                    archive.Dispose();
                    if (Directory.Exists(folder))
                        Directory.Delete(folder, true);
                });
                PublishCaptureMilestones(telemetryIdentity, captureStart, captureEnd, default);
                throw;
            }
        }

        private static void PublishCaptureMilestones(SyncTelemetryIdentity identity, SyncTelemetryPoint captureStart, SyncTelemetryPoint captureEnd, SyncTelemetryPoint queued)
        {
            SyncTelemetry.MarkAt(SyncProfile.InitialTransfer, identity, SyncMilestone.CaptureStart, captureStart);
            SyncTelemetry.MarkAt(SyncProfile.InitialTransfer, identity, SyncMilestone.CaptureEnd, captureEnd);
            SyncTelemetry.MarkAt(SyncProfile.InitialTransfer, identity, SyncMilestone.Queued, queued);
        }

        private static ScenePayload Capture(Base3DScene scene, SceneArchive archive, string transferId, string sessionId, ulong revision, Dictionary<string, string> standardFiles)
        {
            // Only anatomy belonging to this scene is transferable. Desktop preload
            // caches serve future single-patient scenes, outside the current Quest contract.
            Visualization model;
            model = (Visualization)scene.Visualization.Clone();
            archive.CaptureMultiPatientDisplay = model.Patients.Count > 1;
            model.Configuration = scene.CaptureConfiguration();
            var payload = new ScenePayload
            {
                TransferId = transferId,
                SessionId = sessionId,
                Revision = revision,
                GlobalContextId = archive.Globals.Id,
                Visualization = model
            };
            payload.StandardFiles = standardFiles;
            foreach (var mesh in scene.MeshManager.Meshes)
                payload.Meshes.Add(CaptureMesh(mesh, null, archive));
            foreach (var mri in scene.MRIManager.MRIs)
                payload.MRIs.Add(CaptureMRI(mri, null, archive));
            for (int i = 0; i < scene.Columns.Count; i++)
            {
                Column3D column = scene.Columns[i];
                Column target = model.Columns[i];
                column.CaptureConfiguration(target);
                var state = new ColumnState
                {
                    Id = target.ID
                };
                switch (column)
                {
                    case Column3DAnatomy:
                        break;
                    case Column3DIEEG ieeg:
                        ((IEEGColumn)target).Data = ieeg.ColumnIEEGData.Data;
                        break;
                    case Column3DCCEP ccep:
                        ((CCEPColumn)target).Data = ccep.ColumnCCEPData.Data;
                        break;
                    case Column3DStatic staticColumn:
                        ((StaticColumn)target).Data = staticColumn.ColumnStaticData.Data;
                        break;
                    case Column3DFMRI fmri:
                        foreach (var item in fmri.ColumnFMRIData.Data.FMRIs)
                            state.Functional.Add(CaptureFunctional(item.Item1, item.Item2?.ID, archive));
                        break;
                    case Column3DMEG meg:
                        foreach (var item in meg.ColumnMEGData.Data.MEGItems)
                        {
                            var functional = CaptureFunctional(item.FMRI, item.Patient?.ID, archive);
                            functional.Name = item.Label;
                            functional.Values = item.ValuesByChannel;
                            functional.Units = item.UnitByChannel;
                            functional.Frequency = item.Frequency.RawValue;
                            state.Functional.Add(functional);
                        }

                        break;
                    default:
                        throw new InvalidOperationException("Unknown visualization column: " + column.GetType().Name);
                }

                payload.Columns.Add(state);
            }

            return payload;
        }

        private static MeshResource CaptureMesh(Mesh3D mesh, string patient, SceneArchive archive)
        {
            if (!mesh.IsLoaded || mesh.IsInflationInProgress) throw new InvalidOperationException($"Mesh '{mesh.Name}' is not prepared.");
            string standard = ReferenceEquals(mesh.Both, Object3DManager.MNI.GreyMatter.Both) ? "grey" : ReferenceEquals(mesh.Both, Object3DManager.MNI.WhiteMatter.Both) ? "white" : null;
            var resource = new MeshResource { Name = mesh.Name, PatientId = patient, Type = mesh.Type, Standard = standard, Representation = mesh.Representation };
            if (mesh is RuntimeSingleMesh3D preview)
            {
                resource.SourceMRI = preview.SourceMRIName;
                resource.GenerationReport = preview.GenerationReport;
            }

            resource.SimplifiedBoth = archive.AddSurface(mesh.SimplifiedBoth, includeVisibility: false);
            if (mesh is LeftRightMesh3D simplifiedHemispheres)
            {
                resource.SimplifiedLeft = archive.AddSurface(simplifiedHemispheres.SimplifiedLeft, includeVisibility: false);
                resource.SimplifiedRight = archive.AddSurface(simplifiedHemispheres.SimplifiedRight, includeVisibility: false);
            }

            if (standard == null)
            {
                resource.Both = archive.AddSurface(mesh.Both, includeVisibility: false);
                if (mesh is LeftRightMesh3D hemispheres)
                {
                    resource.Left = archive.AddSurface(hemispheres.Left, includeVisibility: false);
                    resource.Right = archive.AddSurface(hemispheres.Right, includeVisibility: false);
                }
            }

            if (mesh.HasInflatedRepresentation)
            {
                var inflated = mesh.ActiveInflatedRepresentation;
                var key = inflated.CacheKey;
                resource.InflationPreset = key.Preset;
                resource.InflatedCoordinates = inflated.CoordinateSpace;
                resource.InflationOptions = new Core.DLL.SurfaceInflationOptions
                {
                    Method = key.Method, Rescale = key.Rescale, IterationCount = key.IterationCount,
                    SmoothingStrength = key.SmoothingStrength, MetricStrength = key.MetricStrength,
                    MaximumStepFraction = key.MaximumStepFraction, ConvergenceTolerance = key.ConvergenceTolerance,
                    MaximumBacktrackingSteps = key.MaximumBacktrackingSteps, FixBoundaryVertices = key.FixBoundaryVertices
                };
                resource.InflatedBoth = archive.AddSurface(inflated.Both, includeVisibility: false);
                resource.InflatedSimplifiedBoth = archive.AddSurface(inflated.SimplifiedBoth, includeVisibility: false);
                if (inflated.Left != null)
                {
                    resource.InflatedSimplifiedLeft = archive.AddSurface(inflated.SimplifiedLeft, includeVisibility: false);
                    resource.InflatedSimplifiedRight = archive.AddSurface(inflated.SimplifiedRight, includeVisibility: false);
                }

                if (inflated.Left != null)
                {
                    resource.InflatedLeft = archive.AddSurface(inflated.Left, includeVisibility: false);
                    resource.InflatedRight = archive.AddSurface(inflated.Right, includeVisibility: false);
                }
            }

            return resource;
        }

        private static VolumeResource CaptureMRI(MRI3D mri, string patient, SceneArchive archive)
        {
            if (!mri.IsLoaded) throw new InvalidOperationException($"MRI '{mri.Name}' is not prepared.");
            bool standard = ReferenceEquals(mri.Volume, Object3DManager.MNI.MRI.Volume);
            return new VolumeResource { Name = mri.Name, PatientId = patient, Standard = standard ? "MNI" : null, File = standard ? null : archive.AddFile(mri.Volume.SourceFilePath, mri.Volume.SourceFileSha256, mri.Volume.SourceCompanionSha256) };
        }

        private static FunctionalResource CaptureFunctional(FMRI fmri, string patient, SceneArchive archive)
        {
            if (string.IsNullOrEmpty(fmri.SourceFile)) return new FunctionalResource { Name = fmri.Name, PatientId = patient };
            if (!fmri.Loaded) throw new InvalidOperationException($"Functional MRI '{fmri.Name}' is not prepared.");
            return new FunctionalResource { Name = fmri.Name, PatientId = patient, File = archive.AddFile(fmri.SourceFile, fmri.SourceHash, fmri.SourceCompanionHash), Mask = string.IsNullOrEmpty(fmri.MaskFile) ? null : archive.AddFile(fmri.MaskFile, fmri.MaskHash, fmri.MaskCompanionHash) };
        }
    }
}
