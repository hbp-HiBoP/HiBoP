using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using HBP.Core.Data;
using HBP.Core.Enums;
using HBP.Core.Exceptions;
using HBP.Core.DLL.HbpCore;
using HBP.Core.Object3D;
using HBP.Core.Preferences;
using HBP.Core.Tools;
using HBP.Data.Module3D;
using HBP.Rendering;
using HBP.Sync;
using HBP.Sync.Scene;
using HBP.Tests.PlayMode.Utilities;
using NUnit.Framework;
using UnityEngine.Events;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace HBP.Tests.PlayMode.Module3D
{
    public class Module3DScenePlayModeTests
    {
        [Test]
        public void VisualizationLoadFailureIdentifiesColumnAndPreservesTechnicalCause()
        {
            var cause = new NullReferenceException("Technical details");
            var failure = new VisualizationLoadException("Patient activity", cause, "Responses");
            Assert.That(failure.Title, Is.EqualTo("Visualization could not be opened"));
            Assert.That(failure.Message, Does.Contain("Patient activity").And.Contain("Responses").And.Contain("application log"));
            Assert.That(failure.Message, Does.Not.Contain(cause.Message).And.Not.Contain("NullReferenceException"));
            Assert.That(failure.InnerException, Is.SameAs(cause));
        }

        [TestCase(false), TestCase(true)]
        public async Task QuestSceneSharing_AppliesSavedPreferencesAndUnsubscribesOnDestroy(bool initialValue)
        {
            using PlayModeTempDirectoryScope temp = new();
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            var preferences = PersistentDataManager.UserPreferences;
            preferences.General.Quest.AutomaticallySynchronizeScenes = initialValue;
            var root = new GameObject("Quest scene sharing preferences test");
            root.SetActive(false);
            var manager = root.AddComponent<HBP.Quest.Desktop.QuestManager>();
            try
            {
                root.SetActive(true);
                Assert.That(manager.AutomaticallySynchronizeScenes, Is.EqualTo(initialValue));
                var edited = (UserPreferences)preferences.Clone();
                edited.General.Quest.AutomaticallySynchronizeScenes = !initialValue;
                Assert.That(manager.AutomaticallySynchronizeScenes, Is.EqualTo(initialValue));
                preferences.Copy(edited);
                preferences.Save();
                Assert.That(manager.AutomaticallySynchronizeScenes, Is.EqualTo(!initialValue));

                int changes = 0;
                manager.OnChanged.AddListener(() => changes++);
                UnityEngine.Object.Destroy(root);
                await UniTask.NextFrame();
                changes = 0;
                preferences.General.Quest.AutomaticallySynchronizeScenes = initialValue;
                preferences.Save();
                Assert.That(changes, Is.Zero, "A destroyed Quest manager must stop observing preference saves.");
            }
            finally
            {
                if (root != null) UnityEngine.Object.Destroy(root);
            }
        }

        [Test]
        public void InitiallyActiveScene_StillSelectsItsContextWhenShown()
        {
            using var scope = new PlayModeSceneScope("InitialDesktopVisibility");
            var scene = CreateBaseScene(scope, "Initially active scene");
            scene.gameObject.SetActive(true);
            Base3DScene selected = null;
            int visibilityChanges = 0;
            Module3DMain.OnSelectScene.AddListener(value => selected = value);
            scene.OnChangeVisibleState.AddListener(_ => visibilityChanges++);
            scene.UpdateVisibleState(true);
            Assert.That(selected, Is.SameAs(scene));
            Assert.That(scene.IsSelected, Is.True);
            Assert.That(visibilityChanges, Is.Zero, "Window activation must not publish a redundant scientific visibility mutation.");
        }

#if UNITY_EDITOR
        [TestCase("iEEG", false), TestCase("iEEG", true)]
        [TestCase("CCEP", false), TestCase("CCEP", true)]
        [TestCase("Static", false), TestCase("Static", true)]
        public async Task FunctionalVisualization_OpensWithAutomaticOrSavedRatioThresholds(string type, bool savedRatios)
        {
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scope = new("FunctionalVisualizationOpening");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            typeof(ApplicationState).GetProperty(nameof(ApplicationState.DataPath), BindingFlags.Static | BindingFlags.Public).SetValue(null, Path.GetFullPath("Assets/Data"));
            var project = CreateMinimalAnatomicProject();
            var visualization = project.Visualizations.Single();
            var patient = visualization.Patients.Single();
            string siteID = patient.ID + "_" + patient.Sites.Single().Name;
            var ev = new HBP.Core.Data.Event("event", new[] { 1 }, MainSecondaryEnum.Main);
            var sub = new SubBloc("sub", 0, MainSecondaryEnum.Main, new TimeWindow(0, 30), new TimeWindow(0, 0), new[] { ev }, Array.Empty<Icon>(), Array.Empty<Treatment>());
            var bloc = new Bloc("bloc", 0, "", "sub_event_CODE", new[] { sub });
            var stats = new Dictionary<SubBloc, List<SubBlocEventsStatistics>> { [sub] = new() { new SubBlocEventsStatistics { StatisticsByEvent = new() { [ev] = new EventStatistics() } } } };
            var timeline = new Timeline(bloc, stats, new Dictionary<SubBloc, int> { [sub] = 0 }, new Frequency(100));
            var values = Enumerable.Range(0, timeline.Length).Select(index => index == 0 ? -10f : 10f).ToArray();
            var ieeg = new IEEGColumn { Name = "Opening iEEG", Bloc = bloc };
            ieeg.Data.Timeline = ieeg.Data.ProjectionTimeline = timeline;
            ieeg.Data.ProcessedValuesByChannel[siteID] = values;
            var ccep = new CCEPColumn { Name = "Opening CCEP", Bloc = bloc };
            ccep.Data.Timeline = ccep.Data.ProjectionTimeline = timeline;
            ccep.Data.ProcessedValuesByChannelIDByStimulatedChannelID[siteID] = new() { [siteID] = values };
            ccep.Data.UnityByChannelIDByStimulatedChannelID[siteID] = new() { [siteID] = "uV" };
            ccep.Data.DataByChannelIDByStimulatedChannelID[siteID] = new();
            ccep.Data.StatisticsByChannelIDByStimulatedChannelID[siteID] = new();
            ccep.CCEPConfiguration.SiteID = siteID;
            var stat = new StaticColumn { Name = "Opening static" };
            stat.Data.ValueByChannelIDByLabel["low"] = new() { [siteID] = -10f };
            stat.Data.ValueByChannelIDByLabel["high"] = new() { [siteID] = 10f };
            Column model = type == "iEEG" ? ieeg : type == "CCEP" ? ccep : stat;
            if (savedRatios)
            {
                if (model is StaticColumn staticModel)
                {
                    staticModel.StaticConfiguration.SpanMinRatio = .25f;
                    staticModel.StaticConfiguration.MiddleRatio = .5f;
                    staticModel.StaticConfiguration.SpanMaxRatio = .75f;
                }
                else
                {
                    var configuration = model is IEEGColumn ieegModel ? ieegModel.DynamicConfiguration : ((CCEPColumn)model).CCEPConfiguration;
                    configuration.SpanMinRatio = .25f;
                    configuration.MiddleRatio = .5f;
                    configuration.SpanMaxRatio = .75f;
                }
            }

            visualization.Columns = new() { model };
            var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/3D/Scenes/Scene 3D.prefab");
            var scene = UnityEngine.Object.Instantiate(prefab, scope.Root.transform).GetComponent<Base3DScene>();
            try
            {
                scene.Initialize(visualization);
                await scene.InitializeAsync(visualization, NoProgress, timeout.Token);
                await scene.CompleteInitializationAsync(null, new Progress<float>(), timeout.Token);
                await scene.PrepareRenderingAsync(timeout.Token);
                Assert.That(scene.SceneInformation.Initialized, Is.True);
                var column = scene.Columns.Single();
                Assert.That(column.ActivityGenerator, Is.Not.Null);
                Assert.That(column.Sites, Has.Count.EqualTo(1));
                Assert.That(column.Views, Is.Not.Empty);
                var parameters = column is Column3DStatic staticColumn ? staticColumn.StaticParameters : ((Column3DDynamic)column).DynamicParameters;
                Assert.That(parameters.SpanMax, Is.GreaterThan(parameters.SpanMin));
                if (savedRatios)
                {
                    Assert.That(parameters.SpanMin, Is.EqualTo(-5).Within(.0001f));
                    Assert.That(parameters.Middle, Is.Zero.Within(.0001f));
                    Assert.That(parameters.SpanMax, Is.EqualTo(5).Within(.0001f));
                }
            }
            finally
            {
                await scene.CleanAsync();
                await UniTask.NextFrame();
            }
        }

        [TestCase(false), TestCase(true)]
        public async Task QuestPreferencesReload_FromLoadingWorkerPreservesViewsAndReleasesFailedCapture(bool failInitialCapture)
        {
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scope = new("QuestPreferencesReload");
            typeof(ApplicationState).GetProperty(nameof(ApplicationState.DataPath), BindingFlags.Static | BindingFlags.Public).SetValue(null, Path.GetFullPath("Assets/Data"));
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scope);
            var original = initialized.BaseScene;
            foreach (var column in original.Columns)
            foreach (var site in column.Sites)
                column.ColumnData.BaseConfiguration.ConfigurationBySite[site.Information.FullID] = site.Configuration;
            var view = original.Columns.Single().Views.Single();
            var position = new Vector3(12, 34, 56);
            var rotation = Quaternion.Euler(10, 20, 30);
            var target = new Vector3(1, 2, 3);
            view.SetCamera(position, rotation, target);
            var previousModule = GetModule3DMainInstance();
            CreateRuntimeModule3DMain(scope, "Preferences reload module");
            var module = GetModule3DMainInstance();
            SetPrivateField(module, "m_ScenePrefab", UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/3D/Scenes/Scene 3D.prefab"));
            SetPrivateField(module, "m_ScenesParent", scope.Root.transform);
            SetPrivateField(module, "m_Scenes", new List<Base3DScene> { original });
            var root = new GameObject("Preferences reload Quest manager");
            root.SetActive(false);
            root.transform.SetParent(scope.Root.transform, false);
            var manager = root.AddComponent<HBP.Quest.Desktop.QuestManager>();
            var requested = PersistentDataManager.UserPreferences.Data.EEG.Normalization == NormalizationType.None ? NormalizationType.SubTrial : NormalizationType.None;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                if (failInitialCapture)
                {
                    var camera = GetPrivateField<Camera3D>(view, "m_Camera3D");
                    SetPrivateField(view, "m_Camera3D", null);
                    Exception failure;
                    try
                    {
                        failure = await AsyncPlayModeTestUtilities.CaptureExceptionAsync(() => manager.ReloadForPreferencesAsync(() => Assert.Fail("Preferences must not be applied after a failed capture."), NoProgress, timeout.Token));
                    }
                    finally
                    {
                        SetPrivateField(view, "m_Camera3D", camera);
                    }

                    Assert.That(failure, Is.TypeOf<NullReferenceException>());
                    Assert.That(GetPrivateField<bool>(manager, "reloadingScenes"), Is.False, "Failed configuration capture must release the reload guard so the user can retry.");
                    Assert.That(Module3DMain.Scenes.Single(), Is.SameAs(original));
                }

                bool workerEntered = false, appliedOnMainThread = false;
                var method = new CancelableAsyncMethod(async (progress, token) =>
                {
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
                    workerEntered = !PlayerLoopHelper.IsMainThread;
                    await manager.ReloadForPreferencesAsync(() =>
                    {
                        appliedOnMainThread = PlayerLoopHelper.IsMainThread;
                        Assert.That(Module3DMain.Scenes, Is.Empty, "Old native scenes must be retired before preferences are applied.");
                        PersistentDataManager.UserPreferences.Data.EEG.Normalization = requested;
                    }, progress, stop.Token);
                });
                await method.ExecuteAsync();
                await UniTask.SwitchToMainThread();
                Assert.That(workerEntered, Is.True, "Exercise the same worker entry used by the preferences loading UI.");
                Assert.That(appliedOnMainThread, Is.True);
                Assert.That(GetPrivateField<bool>(manager, "reloadingScenes"), Is.False);
                var reloaded = Module3DMain.Scenes.Single();
                Assert.That(reloaded, Is.Not.SameAs(original));
                Assert.That(reloaded.Visualization, Is.SameAs(initialized.Visualization));
                Assert.That(PersistentDataManager.UserPreferences.Data.EEG.Normalization, Is.EqualTo(requested));
                var reloadedView = reloaded.Columns.Single().Views.Single();
                AssertVectorApproximately(reloadedView.LocalCameraPosition, position);
                Assert.That(Quaternion.Angle(reloadedView.LocalCameraRotation, rotation), Is.LessThan(.001f));
                AssertVectorApproximately(reloadedView.LocalCameraTarget, target);
                if (failInitialCapture)
                {
                    await Module3DMain.RemoveSceneAsync(reloaded);
                    var pending = GetPrivateField<Dictionary<string, (Visualization Visualization, bool Share)>>(manager, "pendingReloads");
                    pending[initialized.Visualization.ID] = (initialized.Visualization, false);
                    var loading = UnityEngine.Object.Instantiate(UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/LoadingCircle/Loading Manager.prefab"));
                    try
                    {
                        await (Task)manager.GetType().GetMethod("RetryFailedScenesAsync", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(manager, new object[] { timeout.Token });
                        Assert.That(pending, Is.Empty);
                        var retried = Module3DMain.Scenes.Single();
                        Assert.That(retried.Visualization, Is.SameAs(initialized.Visualization));
                        AssertVectorApproximately(retried.Columns.Single().Views.Single().LocalCameraPosition, position);
                    }
                    finally
                    {
                        await UniTask.SwitchToMainThread();
                        UnityEngine.Object.DestroyImmediate(loading);
                    }
                }
            }
            finally
            {
                await UniTask.SwitchToMainThread();
                foreach (var scene in Module3DMain.Scenes.ToArray()) await Module3DMain.RemoveSceneAsync(scene);
                UnityEngine.Object.DestroyImmediate(root);
                SetModule3DMainInstance(previousModule);
            }
        }

        [TestCase(true), TestCase(false)]
        public async Task DesktopSceneWindow_UsesInitialVisibilityAndFollowsHideShow(bool initiallyVisible)
        {
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scope = new("DesktopWindowVisibility");
            typeof(ApplicationState).GetProperty(nameof(ApplicationState.DataPath), BindingFlags.Static | BindingFlags.Public).SetValue(null, Path.GetFullPath("Assets/Data"));
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scope);
            var scene = initialized.BaseScene;
            scene.UpdateVisibleState(initiallyVisible, false);
            var singleton = typeof(Singleton<HBP.UI.Module3D.Module3DUI>).GetField("m_Instance", BindingFlags.Static | BindingFlags.NonPublic);
            var previous = singleton.GetValue(null);
            var onAdd = Module3DMain.OnAddScene;
            var onSite = Module3DMain.OnDisplaySiteInformation;
            var onAtlas = Module3DMain.OnDisplayAtlasInformation;
            GameObject root = new("Desktop UI", typeof(RectTransform), typeof(Canvas));
            root.SetActive(false);
            root.transform.SetParent(scope.Root.transform, false);
            var ui = root.AddComponent<HBP.UI.Module3D.Module3DUI>();
            var siteRoot = new GameObject("Site information", typeof(RectTransform));
            siteRoot.transform.SetParent(root.transform, false);
            var site = siteRoot.AddComponent<HBP.UI.Module3D.SiteInfoDisplayer>();
            site.enabled = false;
            foreach (string field in new[] { "m_IEEG", "m_CCEP", "m_Tags" })
            {
                var content = new GameObject(field);
                content.transform.SetParent(siteRoot.transform, false);
                SetPrivateField(site, field, content);
            }

            var atlasRoot = new GameObject("Atlas information", typeof(RectTransform));
            atlasRoot.transform.SetParent(root.transform, false);
            var atlas = atlasRoot.AddComponent<HBP.UI.Module3D.AtlasInfoDisplayer>();
            atlas.enabled = false;
            SetPrivateField(ui, "m_SiteInfoDisplayer", site);
            SetPrivateField(ui, "m_AtlasInfoDisplayer", atlas);
            SetPrivateField(ui, "m_SceneWindowPrefab", UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/3D/UI/Scenes/Scene 3D Window.prefab"));
            Module3DMain.OnAddScene = new();
            Module3DMain.OnDisplaySiteInformation = new();
            Module3DMain.OnDisplayAtlasInformation = new();
            singleton.SetValue(null, null);
            try
            {
                root.SetActive(true);
                Module3DMain.OnAddScene.Invoke(scene);
                var window = HBP.UI.Module3D.Module3DUI.Scenes[scene];
                Assert.That(window.gameObject.activeInHierarchy, Is.EqualTo(initiallyVisible), "The authored Desktop window must match the scene immediately after registration.");
                scene.UpdateVisibleState(true);
                Assert.That(window.gameObject.activeInHierarchy, Is.True);
                Assert.That(window.Scene3DUI.GetComponentInChildren<UnityEngine.UI.RawImage>().gameObject.activeInHierarchy, Is.True, "The authored brain viewport is enabled with its window.");
                scene.UpdateVisibleState(false, false);
                Assert.That(window.gameObject.activeInHierarchy, Is.False);
                scene.UpdateVisibleState(true);
                Assert.That(window.gameObject.activeInHierarchy, Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                singleton.SetValue(null, previous);
                Module3DMain.OnAddScene = onAdd;
                Module3DMain.OnDisplaySiteInformation = onSite;
                Module3DMain.OnDisplayAtlasInformation = onAtlas;
                await CleanSceneOwnedAnatomy(scene);
                await UniTask.SwitchToMainThread();
            }
        }
#endif

        private GenericEvent<Base3DScene> m_OnSelectScene;
        private GenericEvent<Base3DScene> m_OnDeselectScene;
        private GenericEvent<Base3DScene> m_OnMinimizeScene;
        private GenericEvent<Column3D> m_OnSelectColumn;
        private GenericEvent<View3D> m_OnSelectView;
        private UnityEvent m_OnRequestUpdateInToolbar;
        private Module3DMain m_Module3DMainInstance;
        private SharedMaterials m_Module3DMainSharedMaterials;

        [SetUp]
        public void SetUp()
        {
            m_Module3DMainInstance = GetModule3DMainInstance();
            m_OnSelectScene = Module3DMain.OnSelectScene;
            m_OnDeselectScene = Module3DMain.OnDeselectScene;
            m_OnMinimizeScene = Module3DMain.OnMinimizeScene;
            m_OnSelectColumn = Module3DMain.OnSelectColumn;
            m_OnSelectView = Module3DMain.OnSelectView;
            m_OnRequestUpdateInToolbar = Module3DMain.OnRequestUpdateInToolbar;
            if (m_Module3DMainInstance != null)
            {
                m_Module3DMainSharedMaterials = GetPrivateField<SharedMaterials>(m_Module3DMainInstance, "m_SharedMaterials");
                SetPrivateField(m_Module3DMainInstance, "m_SharedMaterials", CreateSharedMaterials());
            }

            Module3DMain.OnSelectScene = new GenericEvent<Base3DScene>();
            Module3DMain.OnDeselectScene = new GenericEvent<Base3DScene>();
            Module3DMain.OnMinimizeScene = new GenericEvent<Base3DScene>();
            Module3DMain.OnSelectColumn = new GenericEvent<Column3D>();
            Module3DMain.OnSelectView = new GenericEvent<View3D>();
            Module3DMain.OnRequestUpdateInToolbar = new UnityEvent();
        }

        [TearDown]
        public void TearDown()
        {
            SetModule3DMainInstance(m_Module3DMainInstance);
            if (m_Module3DMainInstance != null)
            {
                SetPrivateField(m_Module3DMainInstance, "m_SharedMaterials", m_Module3DMainSharedMaterials);
            }

            Module3DMain.OnSelectScene = m_OnSelectScene;
            Module3DMain.OnDeselectScene = m_OnDeselectScene;
            Module3DMain.OnMinimizeScene = m_OnMinimizeScene;
            Module3DMain.OnSelectColumn = m_OnSelectColumn;
            Module3DMain.OnSelectView = m_OnSelectView;
            Module3DMain.OnRequestUpdateInToolbar = m_OnRequestUpdateInToolbar;
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Module3DMain_SelectedSceneColumnAndViewFollowControlledSceneState()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DMainSelection");
            GameObject moduleObject = new("Controlled Module3DMain");
            moduleObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(moduleObject, scene.Scene);
            Module3DMain module = moduleObject.AddComponent<Module3DMain>();
            SetPrivateField(module, "m_SharedMaterials", CreateSharedMaterials());
            SetModule3DMainInstance(module);

            Base3DScene firstScene = CreateBaseScene(scene, "First Scene");
            Base3DScene secondScene = CreateBaseScene(scene, "Second Scene");
            Column3DStatic firstColumn = CreateColumn<Column3DStatic>(scene, "First Scene Column");
            View3D firstView = CreateView(scene, "First Scene View");
            firstColumn.Views.Add(firstView);
            firstScene.Columns.Add(firstColumn);
            SetPrivateField(module, "m_Scenes", new List<Base3DScene> { firstScene, secondScene });

            firstScene.IsSelected = true;
            firstColumn.IsSelected = true;
            firstView.IsSelected = true;

            yield return null;

            Assert.That(Module3DMain.Scenes, Is.EquivalentTo(new[] { firstScene, secondScene }));
            Assert.That(Module3DMain.SelectedScene, Is.SameAs(firstScene));
            Assert.That(Module3DMain.SelectedColumn, Is.SameAs(firstColumn));
            Assert.That(Module3DMain.SelectedView, Is.SameAs(firstView));

            firstScene.IsSelected = false;
            secondScene.IsSelected = true;

            yield return null;

            Assert.That(Module3DMain.SelectedScene, Is.SameAs(secondScene));
            Assert.That(Module3DMain.SelectedColumn, Is.Null);
            Assert.That(Module3DMain.SelectedView, Is.Null);
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Base3DScene_ManualColumnsExposeVariantListsAndSelection()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DColumns");
            Base3DScene baseScene = scene.Root.AddComponent<Base3DScene>();

            Column3DAnatomy anatomy = CreateColumn<Column3DAnatomy>(scene, "Anatomy Column");
            Column3DIEEG ieeg = CreateColumn<Column3DIEEG>(scene, "IEEG Column");
            Column3DCCEP ccep = CreateColumn<Column3DCCEP>(scene, "CCEP Column");
            Column3DFMRI fmri = CreateColumn<Column3DFMRI>(scene, "FMRI Column");
            Column3DMEG meg = CreateColumn<Column3DMEG>(scene, "MEG Column");
            Column3DStatic stat = CreateColumn<Column3DStatic>(scene, "Static Column");

            baseScene.Columns.Add(anatomy);
            baseScene.Columns.Add(ieeg);
            baseScene.Columns.Add(ccep);
            baseScene.Columns.Add(fmri);
            baseScene.Columns.Add(meg);
            baseScene.Columns.Add(stat);

            ccep.IsSelected = true;

            yield return null;

            Assert.That(baseScene.Columns, Has.Count.EqualTo(6));
            Assert.That(baseScene.ColumnsAnatomy, Is.EquivalentTo(new[] { anatomy }));
            Assert.That(baseScene.ColumnsDynamic, Is.EquivalentTo(new Column3DDynamic[] { ieeg, ccep }));
            Assert.That(baseScene.ColumnsIEEG, Is.EquivalentTo(new[] { ieeg }));
            Assert.That(baseScene.ColumnsCCEP, Is.EquivalentTo(new[] { ccep }));
            Assert.That(baseScene.ColumnsFMRI, Is.EquivalentTo(new[] { fmri }));
            Assert.That(baseScene.ColumnsMEG, Is.EquivalentTo(new[] { meg }));
            Assert.That(baseScene.ColumnsStatic, Is.EquivalentTo(new[] { stat }));
            Assert.That(baseScene.SelectedColumn, Is.SameAs(ccep));
            Assert.That(baseScene.ViewLineNumber, Is.EqualTo(0));
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Base3DScene_UpdateVisibleStatePublishesVisibilityAndSelectionEvents()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DVisibleState");
            Base3DScene baseScene = CreateBaseScene(scene, "Visible State Scene");
            baseScene.gameObject.SetActive(true);
            Column3DStatic column = CreateColumn<Column3DStatic>(scene, "Visible State Column");
            View3D view = CreateControlledView(scene, "Visible State View", out _, out _);
            column.Views.Add(view);
            baseScene.Columns.Add(column);
            column.IsSelected = true;
            view.IsSelected = true;

            List<bool> visibleStates = new();
            Base3DScene minimizedScene = null;
            Base3DScene selectedScene = null;
            Column3D selectedColumn = null;
            View3D selectedView = null;
            baseScene.OnChangeVisibleState.AddListener(visibleStates.Add);
            Module3DMain.OnMinimizeScene.AddListener(sceneValue => minimizedScene = sceneValue);
            Module3DMain.OnSelectScene.AddListener(sceneValue => selectedScene = sceneValue);
            Module3DMain.OnSelectColumn.AddListener(columnValue => selectedColumn = columnValue);
            Module3DMain.OnSelectView.AddListener(viewValue => selectedView = viewValue);

            baseScene.UpdateVisibleState(false);
            yield return null;

            Assert.That(baseScene.gameObject.activeSelf, Is.False);
            Assert.That(baseScene.IsSelected, Is.False);
            Assert.That(minimizedScene, Is.SameAs(baseScene));

            baseScene.UpdateVisibleState(true);
            yield return null;

            Assert.That(baseScene.gameObject.activeSelf, Is.True);
            Assert.That(baseScene.IsSelected, Is.True);
            Assert.That(selectedScene, Is.SameAs(baseScene));
            Assert.That(selectedColumn, Is.SameAs(column));
            Assert.That(selectedView, Is.SameAs(view));
            Assert.That(visibleStates, Is.EqualTo(new[] { false, true }));
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Base3DScene_SelectionRaisesModule3DSelectionEvents()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DSceneSelection");
            Base3DScene baseScene = scene.Root.AddComponent<Base3DScene>();
            Base3DScene selectedScene = null;
            Base3DScene deselectedScene = null;

            void OnSelect(Base3DScene selected) => selectedScene = selected;
            void OnDeselect(Base3DScene deselected) => deselectedScene = deselected;

            Module3DMain.OnSelectScene.AddListener(OnSelect);
            Module3DMain.OnDeselectScene.AddListener(OnDeselect);
            try
            {
                baseScene.IsSelected = true;
                baseScene.IsSelected = false;

                yield return null;

                Assert.That(selectedScene, Is.SameAs(baseScene));
                Assert.That(deselectedScene, Is.SameAs(baseScene));
            }
            finally
            {
                Module3DMain.OnSelectScene.RemoveListener(OnSelect);
                Module3DMain.OnDeselectScene.RemoveListener(OnDeselect);
            }
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Base3DScene_RemoveViewLine_RemovesViewsFromAllColumnsAndSelectsFallback()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DRemoveViewLine");
            Base3DScene baseScene = CreateBaseScene(scene, "Remove View Scene");
            Column3DAnatomy firstColumn = CreateColumn<Column3DAnatomy>(scene, "First Column");
            Column3DStatic secondColumn = CreateColumn<Column3DStatic>(scene, "Second Column");
            View3D firstColumnFirstView = CreateView(scene, "First Column View 0");
            View3D firstColumnSecondView = CreateView(scene, "First Column View 1");
            View3D secondColumnFirstView = CreateView(scene, "Second Column View 0");
            View3D secondColumnSecondView = CreateView(scene, "Second Column View 1");

            firstColumn.Views.Add(firstColumnFirstView);
            firstColumn.Views.Add(firstColumnSecondView);
            secondColumn.Views.Add(secondColumnFirstView);
            secondColumn.Views.Add(secondColumnSecondView);
            baseScene.Columns.Add(firstColumn);
            baseScene.Columns.Add(secondColumn);
            firstColumn.IsSelected = true;
            firstColumnSecondView.IsSelected = true;
            int removedLine = -1;
            baseScene.OnRemoveViewLine.AddListener(line => removedLine = line);

            baseScene.RemoveViewLine(1);

            yield return null;

            Assert.That(baseScene.ViewLineNumber, Is.EqualTo(1));
            Assert.That(firstColumn.Views, Is.EquivalentTo(new[] { firstColumnFirstView }));
            Assert.That(secondColumn.Views, Is.EquivalentTo(new[] { secondColumnFirstView }));
            Assert.That(firstColumn.SelectedView, Is.SameAs(firstColumnFirstView));
            Assert.That(removedLine, Is.EqualTo(1));
            Assert.That(firstColumnSecondView == null, Is.True);
            Assert.That(secondColumnSecondView == null, Is.True);
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Column3D_SelectionMinimizeAndActivityAlphaRaiseObservableEvents()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DColumnState");
            Column3DStatic column = CreateColumn<Column3DStatic>(scene, "Observable Column");
            Column3D selectedColumn = null;
            int minimizedUpdates = 0;
            int alphaUpdates = 0;

            void OnSelect(Column3D selected) => selectedColumn = selected;

            Module3DMain.OnSelectColumn.AddListener(OnSelect);
            column.OnChangeMinimizedState.AddListener(() => minimizedUpdates++);
            column.OnUpdateActivityAlpha.AddListener(() => alphaUpdates++);
            try
            {
                column.IsSelected = true;
                column.IsMinimized = true;
                column.IsMinimized = true;
                column.ActivityAlpha = 0.45f;
                column.ActivityAlpha = 0.45f;

                yield return null;

                Assert.That(selectedColumn, Is.SameAs(column));
                Assert.That(column.IsMinimized, Is.True);
                Assert.That(column.ActivityAlpha, Is.EqualTo(0.45f).Within(0.0001f));
                Assert.That(minimizedUpdates, Is.EqualTo(1));
                Assert.That(alphaUpdates, Is.EqualTo(1));
            }
            finally
            {
                Module3DMain.OnSelectColumn.RemoveListener(OnSelect);
            }
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Column3D_LoadAndSaveConfigurationSynchronizesActivityAlpha()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DColumnConfiguration");
            Column3DAnatomy column = CreateColumn<Column3DAnatomy>(scene, "Configured Column");
            HBP.Core.Data.AnatomicColumn columnData = new("configured-column", new HBP.Core.Data.BaseConfiguration(0.33f, new System.Collections.Generic.Dictionary<string, HBP.Core.Data.SiteConfiguration>()), new HBP.Core.Data.AnatomicConfiguration("module3d-scene-anatomic-config-001"), "module3d-scene-anatomic-column-001");
            SetAutoProperty(column, "ColumnData", columnData);
            SetAutoProperty(column, "Sites", new System.Collections.Generic.List<HBP.Core.Object3D.Site>());

            column.LoadConfiguration();
            column.ActivityAlpha = 0.66f;
            column.SaveConfiguration();

            yield return null;

            Assert.That(column.ActivityAlpha, Is.EqualTo(0.66f).Within(0.0001f));
            Assert.That(columnData.BaseConfiguration.ActivityAlpha, Is.EqualTo(0.66f).Within(0.0001f));
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Column3D_SiteRenderingPreservesVisibilityStatesAlphaGainAndPicking()
        {
            using PlayModeSceneScope scene = new("Module3DScenePhase3SiteRendering");
            CreateRuntimeModule3DMain(scene, "Phase 3 Site Rendering Module");
            Column3DAnatomy column = CreateColumn<Column3DAnatomy>(scene, "Phase 3 Site Rendering Column");
            GameObject sitesParent = new("Sites");
            SceneManager.MoveGameObjectToScene(sitesParent, scene.Scene);

            GameObject siteObject = new("Phase 3 Site");
            siteObject.transform.SetParent(sitesParent.transform, false);
            siteObject.AddComponent<MeshFilter>().sharedMesh = SharedMeshes.Site;
            MeshRenderer renderer = siteObject.AddComponent<MeshRenderer>();
            siteObject.AddComponent<SphereCollider>();
            HBP.Core.Object3D.Site site = siteObject.AddComponent<HBP.Core.Object3D.Site>();
            site.State.Color = Color.green;
            SetAutoProperty(column, "Sites", new List<HBP.Core.Object3D.Site> { site });

            site.State.IsMasked = true;
            column.UpdateSitesRendering(false, false, true, 1.0f);
            Assert.That(site.IsActive, Is.False, "masked");

            site.State.IsMasked = false;
            site.State.IsOutOfROI = true;
            column.UpdateSitesRendering(false, false, true, 1.0f);
            Assert.That(site.IsActive, Is.False, "outside ROI");

            column.UpdateSitesRendering(true, false, true, 1.0f);
            Assert.That(site.IsActive, Is.True, "show all sites");
            Assert.That(renderer.sharedMaterial.color.a, Is.EqualTo(0.5f).Within(0.0001f), "normal alpha");

            site.State.IsFiltered = false;
            column.UpdateSitesRendering(true, false, true, 1.0f);
            Assert.That(site.IsActive, Is.False, "filtered");

            site.State.IsFiltered = true;
            site.State.IsOutOfROI = false;
            site.State.IsBlackListed = true;
            column.UpdateSitesRendering(true, true, true, 1.0f);
            Assert.That(site.IsActive, Is.False, "hidden blacklist");

            column.UpdateSitesRendering(true, false, true, 1.0f);
            Assert.That(site.IsActive, Is.True, "visible blacklist");
            Assert.That(renderer.sharedMaterial.color, Is.EqualTo(Color.black));

            site.State.IsBlackListed = false;
            site.State.IsHighlighted = true;
            column.UpdateSitesRendering(true, false, true, 2.0f);
            Assert.That(renderer.sharedMaterial.color.a, Is.EqualTo(1.0f).Within(0.0001f), "highlight alpha");
            Assert.That(site.transform.localScale, Is.EqualTo(Vector3.one * 2.0f), "gain");

            Physics.SyncTransforms();
            RaycastHitResult result = column.Raycast(new Ray(new Vector3(0, 0, -5), Vector3.forward), 1 << siteObject.layer, out RaycastHit hit);
            Assert.That(result, Is.EqualTo(RaycastHitResult.Site));
            Assert.That(hit.collider.GetComponent<HBP.Core.Object3D.Site>(), Is.SameAs(site));

            yield return null;
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator View3D_MinimizeSelectionAndCameraCircleStateUseControlledCameraGraph()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DViewCamera");
            GameObject viewObject = new("Synthetic View3D");
            viewObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(viewObject, scene.Scene);

            View3D view = viewObject.AddComponent<View3D>();
            Camera3D camera3D = viewObject.AddComponent<Camera3D>();
            Camera camera = viewObject.AddComponent<Camera>();
            LineRenderer circleX = CreateLineRenderer(scene, "Circle X");
            LineRenderer circleY = CreateLineRenderer(scene, "Circle Y");
            LineRenderer circleZ = CreateLineRenderer(scene, "Circle Z");
            SetPrivateField(view, "m_Camera3D", camera3D);
            SetPrivateField(view, "m_RegularCullingMask", 1 << 3);
            SetPrivateField(view, "m_MinimizedCullingMask", 0);
            SetPrivateField(camera3D, "m_Camera", camera);
            SetPrivateField(camera3D, "m_CircleX", circleX);
            SetPrivateField(camera3D, "m_CircleY", circleY);
            SetPrivateField(camera3D, "m_CircleZ", circleZ);

            View3D selectedView = null;
            int selectedUpdates = 0;
            void OnSelect(View3D selected) => selectedView = selected;

            Module3DMain.OnSelectView.AddListener(OnSelect);
            view.OnSelect.AddListener(() => selectedUpdates++);
            try
            {
                view.IsMinimized = true;
                view.IsMinimized = false;
                view.IsSelected = true;
                view.AutomaticRotation = true;
                view.AutomaticRotationSpeed = 3.5f;
                view.DisplayRotationCircles = true;

                yield return null;

                Assert.That(camera.enabled, Is.True);
                Assert.That(camera.cullingMask, Is.EqualTo(1 << 3));
                Assert.That(selectedView, Is.SameAs(view));
                Assert.That(selectedUpdates, Is.EqualTo(1));
                Assert.That(view.AutomaticRotation, Is.True);
                Assert.That(view.AutomaticRotationSpeed, Is.EqualTo(3.5f).Within(0.0001f));
                Assert.That(circleX.gameObject.activeSelf, Is.True);
                Assert.That(circleY.gameObject.activeSelf, Is.True);
                Assert.That(circleZ.gameObject.activeSelf, Is.True);
            }
            finally
            {
                Module3DMain.OnSelectView.RemoveListener(OnSelect);
            }
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Camera3D_ZoomAndStrafeRespectConfiguredTargetAndDistanceLimits()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DCameraMovement");
            GameObject cameraObject = new("Synthetic Camera3D");
            cameraObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(cameraObject, scene.Scene);

            Camera3D camera3D = cameraObject.AddComponent<Camera3D>();
            Camera camera = cameraObject.AddComponent<Camera>();
            SetPrivateField(camera3D, "m_Camera", camera);
            SetPrivateField(camera3D, "m_MinDistance", 50.0f);
            SetPrivateField(camera3D, "m_MaxDistance", 150.0f);
            SetPrivateField(camera3D, "m_ZoomSpeed", 1.0f);
            SetPrivateField(camera3D, "m_Speed", 1.0f);
            cameraObject.transform.SetPositionAndRotation(new Vector3(0, 0, -100), Quaternion.identity);
            camera3D.Target = Vector3.zero;

            camera3D.Zoom(1000);
            float minDistance = Vector3.Distance(cameraObject.transform.position, camera3D.Target);

            camera3D.Zoom(-1000);
            float maxDistance = Vector3.Distance(cameraObject.transform.position, camera3D.Target);

            camera3D.HorizontalStrafe(10);
            camera3D.VerticalStrafe(5);

            yield return null;

            Assert.That(minDistance, Is.EqualTo(50).Within(0.0001f));
            Assert.That(maxDistance, Is.EqualTo(150).Within(0.0001f));
            Assert.That(camera3D.LocalTarget, Is.EqualTo(new Vector3(-2, -5, 0)));
            Assert.That(cameraObject.transform.position, Is.EqualTo(new Vector3(-2, -5, -150)));
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator View3D_SetViewportAndTargetTextureUpdateTheBackingCamera()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DViewViewport");
            View3D view = CreateControlledView(scene, "Viewport View", out _, out Camera camera);
            RenderTexture firstTexture = new(64, 32, 24);
            RenderTexture secondTexture = new(32, 64, 24);

            view.SetViewport(10, 20, 100, 200);
            view.TargetTexture = firstTexture;
            view.TargetTexture = secondTexture;

            yield return null;

            Assert.That(camera.rect.x, Is.EqualTo(10.0f / Screen.width).Within(0.0001f));
            Assert.That(camera.rect.y, Is.EqualTo(20.0f / Screen.height).Within(0.0001f));
            Assert.That(camera.rect.width, Is.EqualTo(100.0f / Screen.width).Within(0.0001f));
            Assert.That(camera.rect.height, Is.EqualTo(200.0f / Screen.height).Within(0.0001f));
            Assert.That(view.TargetTexture, Is.SameAs(secondTexture));

            firstTexture.Release();
            secondTexture.Release();
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator View3D_DefaultStandardViewsAndCameraTypeUseControlledCameraState()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DStandardViews");
            View3D line0 = CreateControlledView(scene, "Default View 0", out _, out _);
            View3D line1 = CreateControlledView(scene, "Default View 1", out _, out _);
            View3D line2 = CreateControlledView(scene, "Default View 2", out _, out _);
            line0.LineID = 0;
            line1.LineID = 1;
            line2.LineID = 2;

            line0.Default();
            line1.Default();
            line2.Default();
            line0.CameraType = CameraControl.Orbital;

            yield return null;

            Assert.That(Vector3.Distance(line0.LocalCameraPosition, line0.LocalCameraTarget), Is.EqualTo(100).Within(0.0001f));
            Assert.That(Vector3.Distance(line1.LocalCameraPosition, line1.LocalCameraTarget), Is.EqualTo(100).Within(0.0001f));
            Assert.That(Vector3.Distance(line2.LocalCameraPosition, line2.LocalCameraTarget), Is.EqualTo(100).Within(0.0001f));
            Assert.That(Mathf.Abs(Quaternion.Dot(line0.LocalCameraRotation, line1.LocalCameraRotation)), Is.LessThan(0.999f));
            Assert.That(Mathf.Abs(Quaternion.Dot(line1.LocalCameraRotation, line2.LocalCameraRotation)), Is.LessThan(0.999f));
            Assert.That(line0.CameraType, Is.EqualTo(CameraControl.Orbital));
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Base3DScene_CameraTypeAndAutomaticRotationPropagateToControlledViews()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DCameraPropagation");
            Base3DScene baseScene = CreateBaseScene(scene, "Camera Propagation Scene");
            Column3DStatic firstColumn = CreateColumn<Column3DStatic>(scene, "First Propagation Column");
            Column3DStatic secondColumn = CreateColumn<Column3DStatic>(scene, "Second Propagation Column");
            View3D firstView = CreateControlledView(scene, "First Propagation View", out _, out _);
            View3D secondView = CreateControlledView(scene, "Second Propagation View", out _, out _);
            firstColumn.Views.Add(firstView);
            secondColumn.Views.Add(secondView);
            baseScene.Columns.Add(firstColumn);
            baseScene.Columns.Add(secondColumn);

            baseScene.CameraType = CameraControl.Orbital;
            baseScene.AutomaticRotation = true;
            baseScene.AutomaticRotationSpeed = 12.5f;

            yield return null;

            Assert.That(firstView.CameraType, Is.EqualTo(CameraControl.Orbital));
            Assert.That(secondView.CameraType, Is.EqualTo(CameraControl.Orbital));
            Assert.That(firstView.AutomaticRotation, Is.True);
            Assert.That(secondView.AutomaticRotation, Is.True);
            Assert.That(firstView.AutomaticRotationSpeed, Is.EqualTo(12.5f).Within(0.0001f));
            Assert.That(secondView.AutomaticRotationSpeed, Is.EqualTo(12.5f).Within(0.0001f));
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator Base3DScene_GenerateExportDirectoryUsesProjectVisualizationAndConfiguredExportRoot()
        {
            using PlayModeTempDirectoryScope temp = new();
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneModule3DExportDirectory");
            Project project = PlayModeProjectHarness.CreateAndLoadCompleteProject();
            string exportRoot = temp.GetPath("exports");
            PersistentDataManager.UserPreferences.General.Project.DefaultExportLocation = exportRoot;
            Base3DScene baseScene = CreateBaseScene(scene, "Export Directory Scene");
            Visualization visualization = project.Visualizations.Single();

            baseScene.Initialize(visualization);
            string directory = baseScene.GenerateExportDirectory();

            yield return null;

            Assert.That(directory, Is.EqualTo(Path.Combine(exportRoot, project.Name, visualization.Name)));
            Assert.That(Directory.Exists(directory), Is.True);
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator ROIManager_UpdateROIMasksWithoutSelectedROIMarksSitesOutOfROIAndKeepsProjection()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DROIManager");
            using PlayModeModule3DTestHarness harness = new(scene.Scene);
            GameObject managerObject = new("ROI Manager");
            SceneManager.MoveGameObjectToScene(managerObject, scene.Scene);
            ROIManager roiManager = managerObject.AddComponent<ROIManager>();
            SetPrivateField(roiManager, "m_Scene", harness.Scene);
            foreach (Core.Object3D.Site site in harness.Scene.Columns.SelectMany(column => column.Sites))
            {
                site.State.IsOutOfROI = false;
            }

            roiManager.UpdateROIMasks();

            yield return null;

            Assert.That(harness.Scene.Columns.SelectMany(column => column.Sites).Select(site => site.State.IsOutOfROI), Is.All.True);
            Assert.That(harness.Scene.SceneInformation.GeneratorNeedsUpdate, Is.False);
            Assert.That(harness.Scene.SceneInformation.SitesNeedUpdate, Is.True);
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeMigration")]
        public IEnumerator ROI_ContainsUsesStrictSphereUnion()
        {
            using PlayModeSceneScope scene = new("Module3DSceneManagedROIGeometry");
            CreateRuntimeModule3DMain(scene, "Managed ROI Geometry Module");
            ROI roi = CreateRuntimeROI(scene, "Managed ROI Geometry");

            roi.AddSphere(Module3DMain.DEFAULT_MESHES_LAYER, "Sphere A", Vector3.zero, 1.0f);
            roi.AddSphere(Module3DMain.DEFAULT_MESHES_LAYER, "Sphere B", new Vector3(3, 0, 0), 0.5f);

            yield return null;

            Assert.That(roi.Contains(Vector3.zero), Is.True);
            Assert.That(roi.Contains(new Vector3(0.5f, 0, 0)), Is.True);
            Assert.That(roi.Contains(new Vector3(1.0f, 0, 0)), Is.False);
            Assert.That(roi.Contains(new Vector3(2.0f, 0, 0)), Is.False);
            Assert.That(roi.Contains(new Vector3(3.0f, 0, 0)), Is.True);
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeMigration")]
        [Category("PreviewSurface.Increment5")]
        public IEnumerator ROI_UpdateMaskTracksSphereAddResizeMoveAndRemove()
        {
            using PlayModeSceneScope scene = new("Module3DSceneManagedROIMask");
            CreateRuntimeModule3DMain(scene, "Managed ROI Mask Module");
            ROI roi = CreateRuntimeROI(scene, "Managed ROI Mask");
            List<HBP.Core.Object3D.Site> sites = new()
            {
                CreateRuntimeSite(scene, "Center", Vector3.zero),
                CreateRuntimeSite(scene, "ResizeTarget", new Vector3(1.05f, 0, 0)),
                CreateRuntimeSite(scene, "MoveTarget", new Vector3(3.0f, 0, 0))
            };
            bool[] mask = new bool[sites.Count];

            roi.UpdateMask(sites, mask);
            Assert.That(mask, Is.EqualTo(new[] { true, true, true }));

            roi.AddSphere(Module3DMain.DEFAULT_MESHES_LAYER, "Sphere", Vector3.zero, 1.0f);
            roi.UpdateMask(sites, mask);
            Assert.That(mask, Is.EqualTo(new[] { false, true, true }));

            roi.ChangeSelectedSphereSize(1.0f);
            roi.UpdateMask(sites, mask);
            Assert.That(mask, Is.EqualTo(new[] { false, false, true }));

            roi.MoveSelectedSphere(new Vector3(3.0f, 0, 0));
            roi.UpdateMask(sites, mask);
            Assert.That(mask, Is.EqualTo(new[] { true, true, false }));

            roi.RemoveSelectedSphere();
            yield return null;

            roi.UpdateMask(sites, mask);
            Assert.That(mask, Is.EqualTo(new[] { true, true, true }));
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeMigration")]
        public IEnumerator ROI_PublicEditingVisibilityRenderingAndEventsUpdateObservableState()
        {
            using PlayModeSceneScope scene = new("Module3DSceneManagedROIPublicOperations");
            CreateRuntimeModule3DMain(scene, "Managed ROI Public Operations Module");
            ROI roi = CreateRuntimeROI(scene, "Managed ROI Public Operations");
            int nameChanges = 0;
            int numberChanges = 0;
            int parameterChanges = 0;
            int selectionChanges = 0;
            roi.OnUpdateROIName.AddListener(() => ++nameChanges);
            roi.OnChangeNumberOfSpheres.AddListener(() => ++numberChanges);
            roi.OnChangeSphereParameters.AddListener(() => ++parameterChanges);
            roi.OnChangeSphereSelectionState.AddListener(() => ++selectionChanges);

            roi.Name = "Language ROI";
            roi.AddSphere(Module3DMain.DEFAULT_MESHES_LAYER, "Sphere A", Vector3.zero, 1.0f);
            HBP.Data.Module3D.Sphere sphere = roi.SelectedSphere;

            Assert.That(roi.Name, Is.EqualTo("Language ROI"));
            Assert.That(nameChanges, Is.EqualTo(1));
            Assert.That(numberChanges, Is.EqualTo(1));
            Assert.That(selectionChanges, Is.EqualTo(1), "Adding the first sphere selects it once.");
            Assert.That(sphere, Is.Not.Null);
            Assert.That(sphere.Selected, Is.True);
            roi.SelectSphere(0);
            Assert.That(selectionChanges, Is.EqualTo(1), "Selecting the current sphere leaves the selection unchanged.");

            roi.MoveSelectedSphere(new Vector3(1, 2, 3));
            Assert.That(sphere.Position, Is.EqualTo(new Vector3(1, 2, 3)));
            Assert.That(parameterChanges, Is.EqualTo(1));

            roi.ChangeSelectedSphereSize(0.2f);
            Assert.That(sphere.InfluenceRadius, Is.EqualTo(1.0f));
            Assert.That(parameterChanges, Is.EqualTo(1), "The public dead zone must not resize the sphere.");

            roi.ChangeSelectedSphereSize(-1.0f);
            Assert.That(sphere.InfluenceRadius, Is.EqualTo(0.9f).Within(0.0001f));
            Assert.That(parameterChanges, Is.EqualTo(2), "Moving and resizing the sphere each publish one definition change.");

            roi.SetVisibility(false);
            Assert.That(sphere.gameObject.activeSelf, Is.False);
            roi.SetVisibility(true);
            Assert.That(sphere.gameObject.activeSelf, Is.True);

            int activeLayer = sphere.gameObject.layer;
            int inactiveLayer = LayerMask.NameToLayer("Inactive");
            Assert.That(inactiveLayer, Is.GreaterThanOrEqualTo(0), "The project must define its historical Inactive layer.");
            roi.SetRenderingState(false);
            Assert.That(sphere.gameObject.layer, Is.EqualTo(inactiveLayer));
            roi.SetRenderingState(true);
            Assert.That(sphere.gameObject.layer, Is.EqualTo(activeLayer));

            sphere.SetInfluenceRadius(2.0f);
            sphere.StartAnimation();
            Assert.That(sphere.Radius, Is.EqualTo(1.0f));
            Assert.That(sphere.InfluenceRadius, Is.EqualTo(2.0f));

            yield return new WaitForSeconds(0.1f);

            Assert.That(sphere.Radius, Is.GreaterThan(1.0f));
            Assert.That(sphere.Radius, Is.LessThanOrEqualTo(2.0f));
            Assert.That(sphere.InfluenceRadius, Is.EqualTo(2.0f), "display animation must not change the ROI mask radius");
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeMigration")]
        public IEnumerator ROI_PublicSelectionAndRemovalOperationsChooseClosestAndKeepValidSelection()
        {
            using PlayModeSceneScope scene = new("Module3DSceneManagedROISelectionOperations");
            CreateRuntimeModule3DMain(scene, "Managed ROI Selection Operations Module");
            ROI roi = CreateRuntimeROI(scene, "Managed ROI Selection Operations");
            roi.AddSphere(Module3DMain.DEFAULT_MESHES_LAYER, "Near", Vector3.zero, 1.0f);
            roi.AddSphere(Module3DMain.DEFAULT_MESHES_LAYER, "Far", new Vector3(3, 0, 0), 1.0f);
            yield return null;

            roi.SelectSphere(-1);
            Assert.That(roi.SelectedSphereID, Is.EqualTo(-1));
            Assert.That(roi.SelectedSphere, Is.Null);
            Assert.That(roi.Spheres, Has.All.Matches<HBP.Data.Module3D.Sphere>(sphere => !sphere.Selected));

            Physics.SyncTransforms();
            roi.SelectClosestSphere(new Ray(new Vector3(-5, 0, 0), Vector3.right));
            Assert.That(roi.SelectedSphereID, Is.EqualTo(0));
            Assert.That(roi.SelectedSphere, Is.SameAs(roi.Spheres[0]));

            roi.SelectSphere(1);
            Assert.That(roi.SelectedSphereID, Is.EqualTo(1));
            roi.SelectSphere(99);
            Assert.That(roi.SelectedSphereID, Is.EqualTo(1), "An out-of-range public selection is ignored.");

            roi.RemoveSphere(0);
            Assert.That(roi.Spheres, Has.Count.EqualTo(1));
            Assert.That(roi.SelectedSphereID, Is.EqualTo(0));
            Assert.That(roi.SelectedSphere, Is.SameAs(roi.Spheres[0]));

            roi.RemoveSelectedSphere();
            Assert.That(roi.Spheres, Is.Empty);
            Assert.That(roi.SelectedSphereID, Is.EqualTo(-1));

            roi.MoveSelectedSphere(Vector3.one);
            roi.ChangeSelectedSphereSize(1.0f);
            roi.RemoveSelectedSphere();
            Assert.That(roi.Spheres, Is.Empty);

            yield return null;
        }

        [UnityTest]
        [Category("PlayMode.Module3DScene")]
        public IEnumerator ImplantationManager_ComparingSitesTracksSelectedSiteUntilDisabled()
        {
            using PlayModeSceneScope scene = new("Module3DSceneModule3DImplantationManager");
            using PlayModeModule3DTestHarness harness = new(scene.Scene);

            harness.SourceColumn.SelectSite(harness.SourceSiteA);
            harness.ImplantationManager.ComparingSites = true;

            yield return null;

            Assert.That(harness.ImplantationManager.SiteToCompare, Is.SameAs(harness.SourceSiteA));

            harness.ImplantationManager.ComparingSites = false;

            yield return null;

            Assert.That(harness.ImplantationManager.SiteToCompare, Is.Null);
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("MeshScene.ConfigurationRegression")]
        public async Task Base3DScene_InitializeAsync_WithSyntheticMNIAndAnatomyColumnCreatesLoadedSceneGraph()
        {
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneModule3DInitializeSyntheticMNI");
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene);
            Base3DScene baseScene = initialized.BaseScene;

            Assert.That(baseScene.SceneInformation.Initialized, Is.True);
            Assert.That(baseScene.MeshManager.Meshes, Has.Count.EqualTo(2));
            Assert.That(baseScene.MRIManager.MRIs, Has.Count.EqualTo(1));
            Assert.That(baseScene.ImplantationManager.Implantations, Has.Count.EqualTo(1));
            Assert.That(baseScene.Columns, Has.Count.EqualTo(1));
            Assert.That(baseScene.ColumnsAnatomy, Has.Count.EqualTo(1));
            Assert.That(baseScene.ViewLineNumber, Is.EqualTo(1));
            Assert.That(baseScene.SelectedColumn, Is.SameAs(baseScene.Columns[0]));
            Assert.That(baseScene.SelectedColumn.SelectedView, Is.Not.Null);
            Assert.That(baseScene.SelectedColumn.Sites, Has.Count.EqualTo(1));
            Assert.That(baseScene.SelectedColumn.SelectedSite, Is.SameAs(baseScene.SelectedColumn.Sites[0]));
            Assert.That(baseScene.SelectedColumn.BrainMesh, Is.Not.Null);
            Assert.That(initialized.LoadingMessages, Does.Contain("Loading MNI objects"));
        }

        [TestCase(0), TestCase(1)]
        public async Task DensityReferenceIsPreparedAtLoadWithoutRequestingActivityProjection(int patientCount)
        {
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scope = new("DensityReferenceAtLoad");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            PersistentDataManager.UserPreferences.Visualization._3D.AutomaticEEGUpdate = false;
            var project = CreateMinimalAnatomicProject(patientCount: patientCount);
            var scene = CreateRuntimeBase3DScene(scope);
            bool referencePreparationObserved = false;
            bool referenceOnly = true;
            scene.OnUpdatingGenerators.AddListener(updating =>
            {
                if (!updating || !referenceOnly) return;
                referencePreparationObserved = true;
                Assert.That(scene.IsActivityProjectionBusy, Is.True);
                Assert.That(scene.IsActivityProjectionComputing, Is.False, "Reference work must not be mistaken for a cancellable activity projection.");
            });
            try
            {
                scene.Initialize(project.Visualizations.Single());
                await scene.InitializeAsync(project.Visualizations.Single(), NoProgress, timeout.Token);
                await scene.CompleteInitializationAsync(() =>
                {
                    WireRuntimeCameraGraph(scene);
                    EnsureRuntimeSiteConfigurations(scene);
                    EnsureRuntimeCutColorSchemes(scene);
                    foreach (var column in scene.Columns)
                    foreach (var site in column.Sites)
                        column.ColumnData.BaseConfiguration.ConfigurationBySite[site.Information.FullID] = site.Configuration;
                }, null, timeout.Token);
                Assert.That(((Column3DAnatomy)scene.Columns.Single()).DensityHistogramBins, Is.Not.Null, "The reference is ready when initialization returns.");
                Assert.That(referencePreparationObserved, Is.True);
                await scene.PrepareRenderingAsync(timeout.Token);
                var column = (Column3DAnatomy)scene.Columns.Single();
                var rule = PersistentDataManager.UserPreferences.Visualization._3D.SiteInfluenceByDistance;
                Assert.That(column.HasDensityReference(rule), Is.True);
                Assert.That(column.DensityHistogramBins, Has.Length.EqualTo(UnityTextureFactory.HistogramBinCount));
                Assert.That(column.AnatomyParameters.ReferenceMaximum, patientCount == 0 ? Is.Zero : Is.GreaterThan(0));
                Assert.That(scene.ProjectionRequested, Is.False);
                Assert.That(scene.IsGeneratorUpToDate, Is.False);
                Assert.That(scene.ActivityFieldVersion, Is.Zero);
                Assert.That(scene.IsActivityProjectionComputing, Is.False);
                float maximum = column.AnatomyParameters.ReferenceMaximum;
                var bins = column.DensityHistogramBins;
                column.AnatomyParameters.InfluenceDistance = 30;
                await scene.PrepareRenderingAsync(timeout.Token);
                Assert.That(column.DensityHistogramBins, Is.SameAs(bins));
                Assert.That(column.AnatomyParameters.ReferenceMaximum, Is.EqualTo(maximum));

                referenceOnly = false;
                column.AnatomyParameters.SetSpanRatios(.1f, .4f, .8f);
                foreach (float radius in new[] { 0f, 30f })
                {
                    column.AnatomyParameters.InfluenceDistance = radius;
                    scene.RequestActivityProjection();
                    await scene.PrepareRenderingAsync(timeout.Token);
                    var projectedMaximum = ((HBP.Core.DLL.DensityGenerator)column.ActivityGenerator).MaxDensity;
                    Assert.That(projectedMaximum, patientCount == 0 || radius == 0f ? Is.Zero : Is.GreaterThan(0));
                    Assert.That(column.AnatomyParameters.DensityMaximum, Is.EqualTo(projectedMaximum));
                    Assert.That(column.AnatomyParameters.SpanMax, Is.EqualTo(.8f * projectedMaximum));
                    Assert.That(column.AnatomyParameters.SpanMaxRatio, Is.EqualTo(.8f));
                    Assert.That(column.AnatomyParameters.ReferenceMaximum, Is.EqualTo(maximum));
                    Assert.That(column.DensityHistogramBins, Is.EqualTo(bins));
                }
            }
            finally
            {
                await scene.CleanAsync();
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("MeshScene.ConfigurationRegression")]
        public async Task Base3DScene_InitializeAsync_WithoutPatientsLoadsAnatomicScene()
        {
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneWithoutPatients");
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientCount: 0);

            Assert.That(initialized.Visualization.Patients, Is.Empty);
            Assert.That(initialized.Visualization.IsVisualizable, Is.True);
            Assert.That(initialized.BaseScene.Type, Is.EqualTo(SceneType.MultiPatients));
            Assert.That(initialized.BaseScene.MeshManager.Meshes, Has.Count.EqualTo(2));
            Assert.That(initialized.BaseScene.MeshManager.RuntimePreviewMeshes, Is.Empty);
            Assert.That(initialized.BaseScene.ColumnsAnatomy, Has.Count.EqualTo(1));
            Assert.That(initialized.BaseScene.SelectedColumn, Is.SameAs(initialized.BaseScene.Columns[0]));
            Assert.That(initialized.BaseScene.SelectedColumn.Sites, Is.Empty);
            Assert.That(initialized.BaseScene.SelectedColumn.BrainMesh, Is.Not.Null);
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeDll")]
        [Category("PreviewSurface.Increment4")]
        public async Task Base3DScene_InitializeAsync_WithoutPatientMeshGeneratesOnePreviewPerMRIAndSelectsConfiguredMRI()
        {
            RequireHbpCore();
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneRuntimeMRIPreview");
            const string configuredMeshName = "previous-persistent-mesh";
            MRI preimplantationMRI = new("Preimplantation", NativeFixturePath("Nifti", "mri_t1.nii"), "runtime-preview-mri-pre");
            MRI postimplantationMRI = new("Postimplantation", NativeFixturePath("Nifti", "mri_t1.nii"), "runtime-preview-mri-post");
            Base3DScene baseScene = null;
            try
            {
                var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientMRIs: new[] { preimplantationMRI, postimplantationMRI }, configuredMeshName: configuredMeshName, configuredMRIName: postimplantationMRI.Name);
                baseScene = initialized.BaseScene;
                List<RuntimeSingleMesh3D> previews = baseScene.MeshManager.RuntimePreviewMeshes;
                RuntimeSingleMesh3D preview = previews.Single(mesh => mesh.SourceMRIName == postimplantationMRI.Name);

                Assert.That(previews, Has.Count.EqualTo(2));
                Assert.That(previews.Select(mesh => mesh.SourceMRIName), Is.EqualTo(new[] { "Preimplantation", "Postimplantation" }));
                Assert.That(previews.Select(mesh => mesh.SourceMRI), Is.EqualTo(baseScene.MRIManager.PatientMRIs));
                Assert.That(previews.Select(mesh => mesh.Name), Is.EqualTo(new[] { "MRI preview – Preimplantation", "MRI preview – Postimplantation" }));
                Assert.That(preview.IsLoaded, Is.True);
                Assert.That(baseScene.MeshManager.Meshes, Has.Count.EqualTo(4));
                Assert.That(baseScene.MeshManager.SelectedMesh, Is.SameAs(preview));
                Assert.That(baseScene.MeshManager.MeshPartToDisplay, Is.EqualTo(MeshPart.Both));
                Assert.That(baseScene.Visualization.Patients.Single().Meshes, Is.Empty);
                Assert.That(baseScene.Visualization.Configuration.MeshName, Is.EqualTo(configuredMeshName));
                Assert.That(initialized.LoadingMessages.Count(message => message.StartsWith("Generating MRI preview")), Is.EqualTo(2));

                baseScene.SaveConfiguration();
                Assert.That(baseScene.Visualization.Configuration.MeshName, Is.EqualTo(configuredMeshName));
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeDll")]
        [Category("PreviewSurface.Increment4")]
        public async Task Base3DScene_InitializeAsync_WithPersistentPatientMeshDoesNotGeneratePreview()
        {
            RequireHbpCore();
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DScenePersistentMeshNoPreview");
            MRI patientMRI = new("Preimplantation", NativeFixturePath("Nifti", "mri_t1.nii"), "persistent-mesh-mri");
            SingleMesh patientMesh = new("Grey matter", string.Empty, NativeFixturePath("Meshes", "single_surface.gii"), string.Empty, "persistent-patient-mesh");
            Base3DScene baseScene = null;
            try
            {
                var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientMRIs: new[] { patientMRI }, patientMeshes: new BaseMesh[] { patientMesh }, configuredMeshName: patientMesh.Name);
                baseScene = initialized.BaseScene;

                Assert.That(baseScene.MeshManager.RuntimePreviewMeshes, Is.Empty);
                Assert.That(baseScene.MeshManager.HasPersistentPatientMesh, Is.True);
                Assert.That(baseScene.MeshManager.Meshes, Has.Count.EqualTo(3));
                Assert.That(baseScene.MeshManager.SelectedMesh.Type, Is.EqualTo(MeshType.Patient));
                Assert.That(baseScene.MeshManager.SelectedMesh.Name, Is.EqualTo(patientMesh.Name));
                Assert.That(initialized.LoadingMessages.Any(message => message.StartsWith("Generating MRI preview")), Is.False);
                Assert.That(baseScene.Visualization.Patients.Single().Meshes, Has.Count.EqualTo(1));
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeDll")]
        [Category("PreviewSurface.Increment4")]
        public async Task Base3DScene_InitializeAsync_WhenPreviewExtractionFailsFallsBackToMNI()
        {
            RequireHbpCore();
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneFailedPreviewFallback");
            string invalidNifti = temp.GetPath("invalid-preview.nii");
            WriteEmptyMRI(invalidNifti);
            MRI patientMRI = new("Preimplantation", invalidNifti, "invalid-preview-mri");
            Base3DScene baseScene = null;
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Unable to generate the approximate MRI preview"));
            try
            {
                var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientMRIs: new[] { patientMRI });
                baseScene = initialized.BaseScene;

                Assert.That(baseScene.MeshManager.RuntimePreviewMeshes, Is.Empty);
                Assert.That(baseScene.MeshManager.Meshes, Has.Count.EqualTo(2));
                Assert.That(baseScene.MeshManager.SelectedMesh.Type, Is.EqualTo(MeshType.MNI));
                Assert.That(initialized.LoadingMessages.Any(message => message.StartsWith("Generating MRI preview")), Is.True);
                Assert.That(baseScene.Visualization.Patients.Single().Meshes, Is.Empty);
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeDll")]
        [Category("PreviewSurface.Increment4")]
        public async Task Base3DScene_InitializeAsync_WhenOnePreviewFailsKeepsTheOtherMRIStagesIndependent()
        {
            RequireHbpCore();
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DScenePartialPreviewFailure");
            string invalidNifti = temp.GetPath("invalid-partial-preview.nii");
            WriteEmptyMRI(invalidNifti);
            MRI invalidMRI = new("Preimplantation", invalidNifti, "invalid-partial-preview-mri");
            MRI validMRI = new("Postimplantation", NativeFixturePath("Nifti", "mri_t1.nii"), "valid-partial-preview-mri");
            Base3DScene baseScene = null;
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Unable to generate the approximate MRI preview from 'Preimplantation'"));
            try
            {
                var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientMRIs: new[] { invalidMRI, validMRI }, configuredMRIName: invalidMRI.Name);
                baseScene = initialized.BaseScene;

                RuntimeSingleMesh3D preview = baseScene.MeshManager.RuntimePreviewMeshes.Single();
                Assert.That(preview.SourceMRIName, Is.EqualTo(validMRI.Name));
                Assert.That(baseScene.MeshManager.SelectedMesh, Is.SameAs(preview));
                Assert.That(baseScene.MeshManager.Meshes, Has.Count.EqualTo(3));
                Assert.That(initialized.LoadingMessages.Count(message => message.StartsWith("Generating MRI preview")), Is.EqualTo(2));
                Assert.That(baseScene.Visualization.Patients.Single().Meshes, Is.Empty);
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeDll")]
        [Category("PreviewSurface.Increment4")]
        public async Task Base3DScene_InitializeAsync_MultiPatientSceneDoesNotGeneratePreview()
        {
            RequireHbpCore();
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneMultiPatientNoPreview");
            MRI patientMRI = new("Preimplantation", NativeFixturePath("Nifti", "mri_t1.nii"), "multi-patient-preview-mri");
            Base3DScene baseScene = null;
            try
            {
                var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientMRIs: new[] { patientMRI }, patientCount: 2);
                baseScene = initialized.BaseScene;

                Assert.That(baseScene.Type, Is.EqualTo(SceneType.MultiPatients));
                Assert.That(baseScene.MeshManager.RuntimePreviewMeshes, Is.Empty);
                Assert.That(baseScene.MeshManager.Meshes, Has.Count.EqualTo(2));
                Assert.That(baseScene.MRIManager.MRIs, Has.Count.EqualTo(1));
                Assert.That(initialized.LoadingMessages.Any(message => message.StartsWith("Generating MRI preview")), Is.False);
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeDll")]
        [Category("PreviewSurface.Increment5")]
        public async Task Base3DScene_RuntimePreviewEnforcesAtlasHemisphereFmriAndCcepCapabilities()
        {
            RequireHbpCore();
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneRuntimePreviewCapabilities");
            MRI patientMRI = new("Anatomical MRI", NativeFixturePath("Nifti", "mri_t1.nii"), "runtime-preview-capabilities-mri");
            Base3DScene baseScene = null;
            try
            {
                var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientMRIs: new[] { patientMRI });
                baseScene = initialized.BaseScene;
                RuntimeSingleMesh3D preview = baseScene.MeshManager.RuntimePreviewMeshes.Single();

                Assert.That(baseScene.MeshManager.SelectedMesh, Is.SameAs(preview));
                Assert.That(preview.SupportsMarsAtlas, Is.False);
                Assert.That(preview.SupportsMNIResources, Is.False);
                Assert.That(preview.SupportsHemispheres, Is.False);

                baseScene.MeshManager.SelectMeshPart(MeshPart.Left);
                Assert.That(baseScene.MeshManager.MeshPartToDisplay, Is.EqualTo(MeshPart.Both));

                baseScene.FMRIManager.DisplayIBCContrasts = true;
                baseScene.FMRIManager.DisplayDiFuMo = true;
                baseScene.FMRIManager.DisplayLocalizers = true;
                Assert.That(baseScene.FMRIManager.DisplayIBCContrasts, Is.False);
                Assert.That(baseScene.FMRIManager.DisplayDiFuMo, Is.False);
                Assert.That(baseScene.FMRIManager.DisplayLocalizers, Is.False);

                SetPrivateField(baseScene.AtlasManager, "m_MarsAtlasIndices", new[] { 1 });
                SetPrivateField(baseScene.AtlasManager, "m_JuBrainAtlasIndices", new[] { 1 });
                baseScene.AtlasManager.UpdateAtlasIndices();
                Assert.That(GetPrivateField<int[]>(baseScene.AtlasManager, "m_MarsAtlasIndices"), Is.Null);
                Assert.That(GetPrivateField<int[]>(baseScene.AtlasManager, "m_JuBrainAtlasIndices"), Is.Null);

                GameObject ccepObject = new("Runtime preview CCEP capability probe");
                ccepObject.transform.SetParent(baseScene.transform, false);
                Column3DCCEP ccep = ccepObject.AddComponent<Column3DCCEP>();
                baseScene.Columns.Add(ccep);
                ccep.Mode = Column3DCCEP.CCEPMode.MarsAtlas;

                MethodInfo applyCapabilities = typeof(MeshManager).GetMethod("ApplySelectedMeshCapabilities", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(applyCapabilities, Is.Not.Null);
                applyCapabilities.Invoke(baseScene.MeshManager, null);

                Assert.That(ccep.Mode, Is.EqualTo(Column3DCCEP.CCEPMode.Site));
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        public async Task PrepareRendering_WaitsForExplicitProjectionRequestedFromReadyUntilItCompletes()
        {
            using PlayModeTempDirectoryScope temp = new();
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            PersistentDataManager.UserPreferences.Visualization._3D.AutomaticEEGUpdate = false;
            using PlayModeSceneScope testScene = new("Module3DScenePrepareRenderingExplicitProjection");

            GameObject sceneObject = new("Prepare rendering projection request fixture");
            sceneObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(sceneObject, testScene.Scene);
            Base3DScene scene = sceneObject.AddComponent<Base3DScene>();
            scene.SceneInformation.CompletelyLoaded = true;
            scene.SceneInformation.GeometryNeedsUpdate = false;
            scene.SceneInformation.ProjectionGridNeedsUpdate = false;
            scene.SceneInformation.SurfaceProjectionNeedsUpdate = false;
            scene.SceneInformation.CutsNeedUpdate = false;
            scene.SceneInformation.BaseCutTexturesNeedUpdate = false;
            scene.SceneInformation.FunctionalCutTexturesNeedUpdate = false;
            scene.SceneInformation.GUICutTexturesNeedUpdate = false;
            scene.SceneInformation.FunctionalSurfaceNeedsUpdate = false;
            scene.SceneInformation.SitesNeedUpdate = false;
            SetPrivateField(scene, "m_ProjectionState", ActivityProjectionState.Ready);
            Assert.That(scene.ProjectionState, Is.EqualTo(ActivityProjectionState.Ready));

            scene.RequestActivityProjection();
            Assert.That(scene.IsGeneratorUpToDate, Is.True, "The previous result stays ready until the new request starts.");
            UniTask preparation = scene.PrepareRenderingAsync(CancellationToken.None);
            Assert.That(preparation.Status.IsCompleted(), Is.False, "The prior ready result cannot satisfy a pending explicit request.");

            SetPrivateField(scene, "m_ExplicitProjectionRequestPending", false);
            scene.SceneInformation.GeneratorNeedsUpdate = false;
            scene.SceneInformation.GeneratorUpdateRequested = false;
            SetPrivateField(scene, "m_ProjectionState", ActivityProjectionState.Computing);
            SetPrivateField(scene, "m_UpdatingGenerators", true);
            await UniTask.Yield();
            Assert.That(preparation.Status.IsCompleted(), Is.False, "Preparation remains pending while the requested generation is computing.");

            SetPrivateField(scene, "m_ProjectionState", ActivityProjectionState.Ready);
            SetPrivateField(scene, "m_UpdatingGenerators", false);
            await preparation;

            scene.InvalidateActivityField(clearRenderedActivity: false);
            scene.SceneInformation.GeneratorUpdateRequested = false;
            scene.SceneInformation.SitesNeedUpdate = false;
            Assert.That(scene.ProjectionState, Is.EqualTo(ActivityProjectionState.Stale));
            UniTask idleManualStalePreparation = scene.PrepareRenderingAsync(CancellationToken.None);
            Assert.That(idleManualStalePreparation.Status, Is.EqualTo(UniTaskStatus.Succeeded), "Manual stale state without a pending request remains idle.");
            scene.RequestActivityProjection();
            scene.CancelPendingActivityProjectionRequest();
            Assert.That(scene.ProjectionState, Is.EqualTo(ActivityProjectionState.Stale));
            Assert.That(scene.ExplicitProjectionRequestPending, Is.False);
            await scene.PrepareRenderingAsync(CancellationToken.None);
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeMigration")]
        [Category("NativeDll")]
        [Category("HbpCoreOnly")]
        [Category("PreviewSurface.Increment5")]
        public async Task Base3DScene_HbpCoreComputesRuntimeCutTexturesAndSurfaceActivity()
        {
            if (!HbpCoreRuntime.TryGetVersion(out _, out string error))
            {
                Assert.Ignore($"hbp_core is not installed next to hbp_export yet: {error}");
            }

            using PlayModeTempDirectoryScope temp = new();
            string atlasDirectory = Path.Combine(temp.Path, "data", "Atlases", "MarsAtlas");
            Directory.CreateDirectory(atlasDirectory);
            foreach (string file in AtlasResources.Find("mars").RequiredFiles)
                File.Copy(Path.Combine(Application.dataPath, "Data", "Atlases", "MarsAtlas", file), Path.Combine(atlasDirectory, file));
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            PersistentDataManager.UserPreferences.Visualization._3D.AutomaticEEGUpdate = false;
            using PlayModeSceneScope scene = new("Module3DSceneHbpCoreRuntimeCutAndSurface");
            GameObject moduleObject = new("Controlled Module3DMain For HbpCore");
            moduleObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(moduleObject, scene.Scene);
            Module3DMain module = moduleObject.AddComponent<Module3DMain>();
            SetPrivateField(module, "m_SharedMaterials", CreateSharedMaterials());
            SetPrivateField(module, "m_Scenes", new List<Base3DScene>());
            SetModule3DMainInstance(module);
            MRI patientMRI = new("Anatomical MRI", NativeFixturePath("Nifti", "mri_t1.nii"), "runtime-cut-activity-mri");
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientMRIs: new[] { patientMRI });
            Base3DScene baseScene = initialized.BaseScene;
            Column3D column = baseScene.Columns.Single();

            Assert.That(baseScene.MeshManager.SelectedMesh, Is.TypeOf<RuntimeSingleMesh3D>());
            Assert.That(baseScene.MRIManager.SelectedMRI.Volume.IsLoaded, Is.True);

            await WaitForConditionAsync(() => baseScene.MeshManager.BrainSurface != null && baseScene.MeshManager.BrainSurface.NumberOfVertices > 0 && column.BrainMesh != null && column.BrainMesh.GetComponent<MeshFilter>().mesh.vertexCount > 0, "hbp_core initial brain geometry update");
            baseScene.MRIManager.Select(patientMRI.Name, true);
            await WaitForConditionAsync(() => baseScene.MRIManager.SelectedMRI.Name == patientMRI.Name && !baseScene.SceneInformation.GeometryNeedsUpdate && !baseScene.SceneInformation.ProjectionGridNeedsUpdate, "patient MRI projection-grid update");

            baseScene.AddCutPlane();
            await WaitForConditionAsync(() => baseScene.Cuts.Count == 1 && column.CutTextures.CutGenerators.Count == 1 && !baseScene.SceneInformation.CutsNeedUpdate && !baseScene.SceneInformation.BaseCutTexturesNeedUpdate, "hbp_core cut geometry and base cut texture update", () => FormatCutUpdateDiagnostics(baseScene, column));

            Assert.That(column.CutTextures.CutGenerators[0].CutGeometryGenerator, Is.Not.Null);
            Assert.That(column.CutTextures.BaseBrainCutTextures[0].width, Is.GreaterThan(1));
            Assert.That(column.CutTextures.BaseBrainCutTextures[0].height, Is.GreaterThan(1));
            Assert.That(column.CutTextures.BaseBrainCutTextures[0].GetPixels32().Any(pixel => pixel.r != 0 || pixel.g != 0 || pixel.b != 0), Is.True);

            Assert.That(baseScene.TryGetSurfaceProjectionWarning(out _, out _, out _), Is.True, "The synthetic preview fixture intentionally has partial coverage.");
            baseScene.AllowCurrentSurfaceProjection();
            baseScene.UpdateGenerator();
            await WaitForConditionAsync(() => baseScene.IsGeneratorUpToDate, "hbp_core activity generator update", () => FormatGeneratorDiagnostics(baseScene), 600);
            await WaitForConditionAsync(() => !baseScene.SceneInformation.FunctionalCutTexturesNeedUpdate && !baseScene.SceneInformation.FunctionalSurfaceNeedsUpdate, "hbp_core functional cut and surface update");

            Assert.That(column.ActivityGenerator.ProjectionGrid, Is.SameAs(baseScene.ActivityProjectionGrid));
            Assert.That(column.SurfaceGenerator.ActivityGenerator, Is.SameAs(column.ActivityGenerator));
            Assert.That(column.CutTextures.BrainCutTextures[0].width, Is.EqualTo(column.CutTextures.BaseBrainCutTextures[0].width));
            Assert.That(column.CutTextures.BrainCutTextures[0].height, Is.EqualTo(column.CutTextures.BaseBrainCutTextures[0].height));
            Assert.That(column.SurfaceGenerator.ActivityUV, Has.Length.EqualTo(baseScene.MeshManager.BrainSurface.NumberOfVertices));
            Assert.That(column.SurfaceGenerator.AlphaUV, Has.Length.EqualTo(baseScene.MeshManager.BrainSurface.NumberOfVertices));
            Mesh brainMesh = column.BrainMesh.GetComponent<MeshFilter>().mesh;
            Assert.That(brainMesh.uv2, Has.Length.EqualTo(brainMesh.vertexCount));
            Assert.That(brainMesh.uv3, Has.Length.EqualTo(brainMesh.vertexCount));

            HBP.Core.DLL.ActivityProjectionGrid projectionGrid = baseScene.ActivityProjectionGrid;
            int projectionGridVersion = baseScene.ProjectionGridVersion;
            int activityFieldVersion = baseScene.ActivityFieldVersion;
            int surfaceProjectionVersion = baseScene.SurfaceProjectionVersion;
            Mesh3D alternateMesh = baseScene.MeshManager.Meshes.First(mesh => mesh.IsLoaded && !ReferenceEquals(mesh, baseScene.MeshManager.SelectedMesh));

            var projectedUV = brainMesh.uv3;
            var projectedCut = column.CutTextures.BrainCutTextures[0].GetPixels32();
            var outdatedChanges = new List<bool>();
            baseScene.OnIEEGOutdated.AddListener(outdatedChanges.Add);
            baseScene.ShowAllSites = !baseScene.ShowAllSites;
            baseScene.MeshManager.Select(baseScene.MeshManager.SelectedMesh.Name, true);
            Assert.That(baseScene.ProjectionState, Is.EqualTo(ActivityProjectionState.Ready));
            baseScene.ROIManager.AddROI("Restricted activity");
            Assert.That(baseScene.ProjectionState, Is.EqualTo(ActivityProjectionState.Stale));
            Assert.That(baseScene.HasProjectedActivity, Is.True);
            Assert.That(baseScene.IsGeneratorUpToDate, Is.False);
            baseScene.InvalidateSurfaceMesh();
            baseScene.SceneInformation.FunctionalCutTexturesNeedUpdate = true;
            await WaitForConditionAsync(() => !baseScene.SceneInformation.FunctionalSurfaceNeedsUpdate && !baseScene.SceneInformation.FunctionalCutTexturesNeedUpdate, "displaying retained activity");
            Assert.That(brainMesh.uv3, Is.EqualTo(projectedUV));
            Assert.That(column.CutTextures.BrainCutTextures[0].GetPixels32(), Is.EqualTo(projectedCut));
            baseScene.UpdateGenerator();
            await WaitForConditionAsync(() => baseScene.IsGeneratorUpToDate && baseScene.ActivityFieldVersion > activityFieldVersion, "projection with empty ROI");
            Assert.That(((HBP.Core.DLL.DensityGenerator)column.ActivityGenerator).MaxDensity, Is.Zero);
            activityFieldVersion = baseScene.ActivityFieldVersion;

            baseScene.MeshManager.Select(alternateMesh.Name, true);
            Assert.That(baseScene.SceneInformation.GeneratorNeedsUpdate, Is.True);
            Assert.That(baseScene.ProjectionState, Is.EqualTo(ActivityProjectionState.Absent));
            Assert.That(outdatedChanges, Is.EqualTo(new[] { true, false }));
            await WaitForConditionAsync(() => !baseScene.SceneInformation.GeometryNeedsUpdate && !baseScene.SceneInformation.FunctionalSurfaceNeedsUpdate && baseScene.SurfaceProjectionVersion > surfaceProjectionVersion, "mesh change clears the projection and rebinds the surface");

            Assert.That(baseScene.ActivityProjectionGrid, Is.SameAs(projectionGrid));
            Assert.That(baseScene.ProjectionGridVersion, Is.EqualTo(projectionGridVersion));
            Assert.That(baseScene.ActivityFieldVersion, Is.EqualTo(activityFieldVersion));
            Assert.That(baseScene.HasProjectedActivity, Is.False);
            var densityParameters = ((Column3DAnatomy)column).AnatomyParameters;
            Assert.That(densityParameters.DensityMaximum, Is.EqualTo(densityParameters.ReferenceMaximum));
            Assert.That(baseScene.TryGetSurfaceProjectionWarning(out DialogBoxType projectionDiagnosticType, out string projectionDiagnosticTitle, out string projectionDiagnosticMessage), Is.True);
            Assert.That(projectionDiagnosticType, Is.EqualTo(DialogBoxType.Warning));
            Assert.That(projectionDiagnosticTitle, Is.EqualTo("Activity projection unavailable"));
            Assert.That(projectionDiagnosticMessage, Does.Contain(alternateMesh.Name));
            Assert.That(projectionDiagnosticMessage, Does.Contain(baseScene.MRIManager.SelectedMRI.Name));

            PersistentDataManager.UserPreferences.Visualization._3D.AutomaticEEGUpdate = true;
            Assert.That(baseScene.SceneInformation.GeneratorNeedsUpdate, Is.True);
            Assert.That(baseScene.SceneInformation.ProjectionGridNeedsUpdate, Is.False);
            Assert.That(baseScene.ActivityProjectionGrid, Is.SameAs(projectionGrid));
            Assert.That(baseScene.IsGeneratorUpToDate, Is.False);
            for (int i = 0; i < 10; ++i) await UniTask.Yield();
            Assert.That(column.CutTextures.BrainCutTextures[0].GetPixels32(), Is.EqualTo(column.CutTextures.BaseBrainCutTextures[0].GetPixels32()), "Invalid activity must leave the cuts displaying their anatomical textures.");
            Assert.That(baseScene.ActivityFieldVersion, Is.EqualTo(activityFieldVersion), "Automatic projection must wait silently while surface coverage is incompatible.");

            int incompatibleSurfaceProjectionVersion = baseScene.SurfaceProjectionVersion;
            Mesh incompatibleBrainMesh = column.BrainMesh.GetComponent<MeshFilter>().mesh;
            Vector3[] compatibleVertices = Enumerable.Repeat(baseScene.MRIManager.SelectedMRI.Volume.Center, incompatibleBrainMesh.vertexCount).ToArray();
            baseScene.MeshManager.BrainSurface.SetBuffers(compatibleVertices, incompatibleBrainMesh.triangles);
            baseScene.InvalidateSurfaceProjection();
            await WaitForConditionAsync(() => baseScene.SurfaceProjectionVersion > incompatibleSurfaceProjectionVersion && baseScene.IsGeneratorUpToDate && baseScene.ActivityFieldVersion > activityFieldVersion, "automatic projection after making the surface compatible");
            Assert.That(baseScene.ActivityProjectionGrid, Is.SameAs(projectionGrid));
            Assert.That(baseScene.ProjectionGridVersion, Is.EqualTo(projectionGridVersion));
            PersistentDataManager.UserPreferences.Visualization._3D.AutomaticEEGUpdate = false;
            int recomputedActivityFieldVersion = baseScene.ActivityFieldVersion;

            baseScene.InvalidateProjectionGrid();
            Assert.That(baseScene.SceneInformation.ProjectionGridNeedsUpdate, Is.True);
            Assert.That(baseScene.SceneInformation.SurfaceProjectionNeedsUpdate, Is.True);
            Assert.That(baseScene.IsGeneratorUpToDate, Is.False);
            await WaitForConditionAsync(() => !baseScene.SceneInformation.ProjectionGridNeedsUpdate && baseScene.ProjectionGridVersion > projectionGridVersion, "projection-grid rebuild");

            Assert.That(baseScene.ActivityProjectionGrid, Is.Not.SameAs(projectionGrid));
            Assert.That(baseScene.ActivityFieldVersion, Is.EqualTo(recomputedActivityFieldVersion));
            await CleanSceneOwnedAnatomy(baseScene);
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        public async Task Base3DScene_InitializedMultiColumnViewAndCutLifecycleStaySynchronized()
        {
            using PlayModeTempDirectoryScope temp = new();
            string atlasDirectory = Path.Combine(temp.Path, "data", "Atlases", "MarsAtlas");
            Directory.CreateDirectory(atlasDirectory);
            foreach (string file in AtlasResources.Find("mars").RequiredFiles)
                File.Copy(Path.Combine(Application.dataPath, "Data", "Atlases", "MarsAtlas", file), Path.Combine(atlasDirectory, file));
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneModule3DInitializedLifecycle");
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, 2);
            Base3DScene baseScene = initialized.BaseScene;
            try
            {
                DisplayedObjects displayedObjects = GetPrivateField<DisplayedObjects>(baseScene, "m_DisplayedObjects");
                int addViewLineEvents = 0;
                int removedViewLine = -1;
                int addCutEvents = 0;

                baseScene.OnAddViewLine.AddListener(() => addViewLineEvents++);
                baseScene.OnRemoveViewLine.AddListener(line => removedViewLine = line);
                baseScene.OnAddCut.AddListener(_ => addCutEvents++);

                Assert.That(baseScene.Columns, Has.Count.EqualTo(2));
                Assert.That(baseScene.ViewLineNumber, Is.EqualTo(1));
                Assert.That(baseScene.Columns.Select(column => column.Views.Count), Is.All.EqualTo(1));
                Assert.That(baseScene.Columns.Select(column => column.Sites.Count), Is.All.EqualTo(1));

                baseScene.AddViewLine();
                baseScene.Columns[1].Views[1].IsSelected = true;
                baseScene.RemoveViewLine(1);

                Assert.That(addViewLineEvents, Is.EqualTo(1));
                Assert.That(removedViewLine, Is.EqualTo(1));
                Assert.That(baseScene.ViewLineNumber, Is.EqualTo(1));
                Assert.That(baseScene.Columns.Select(column => column.Views.Count), Is.All.EqualTo(1));
                Assert.That(baseScene.SelectedColumn, Is.SameAs(baseScene.Columns[1]));
                Assert.That(baseScene.SelectedColumn.SelectedView, Is.SameAs(baseScene.Columns[1].Views[0]));

                Core.Object3D.Cut cut = baseScene.AddCutPlane();
                int removeCutEvents = 0;
                cut.OnRemoveCut.AddListener(() => removeCutEvents++);

                Assert.That(addCutEvents, Is.EqualTo(1));
                Assert.That(baseScene.Cuts, Has.Count.EqualTo(1));
                Assert.That(baseScene.Cuts[0].Index, Is.EqualTo(0));
                Assert.That(displayedObjects.BrainCutMeshes, Has.Count.EqualTo(1));
                Assert.That(baseScene.Columns.Select(column => column.BrainCutMeshes.Count), Is.All.EqualTo(1));
                Assert.That(baseScene.SceneInformation.CutsNeedUpdate, Is.True);

                Core.Object3D.Cut secondCut = baseScene.AddCutPlane();
                string secondId = secondCut.ID;
                baseScene.RemoveCutPlane(cut);

                Assert.That(secondCut.ID, Is.EqualTo(secondId));
                Assert.That(secondCut.Index, Is.EqualTo(0));
                baseScene.RemoveCutPlane(secondCut);

                Assert.That(removeCutEvents, Is.EqualTo(1));
                Assert.That(baseScene.Cuts, Is.Empty);
                Assert.That(displayedObjects.BrainCutMeshes, Is.Empty);
                Assert.That(baseScene.Columns.Select(column => column.BrainCutMeshes.Count), Is.All.EqualTo(0));
                Assert.That(baseScene.SceneInformation.CutsNeedUpdate, Is.True);
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeDll")]
        public async Task Base3DScene_AutomaticCutsKeepManualEditsUntilADifferentSiteIsSelected()
        {
            RequireHbpCore();
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneAutomaticCutIdentity");
            MRI patientMRI = new("Anatomical MRI", NativeFixturePath("Nifti", "mri_t1.nii"), "runtime-automatic-cut-mri");
            SingleMesh patientMesh = new("Grey matter", string.Empty, NativeFixturePath("Meshes", "single_surface.gii"), string.Empty, "runtime-automatic-cut-mesh");
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, anatomyColumnCount: 2, patientMRIs: new[] { patientMRI }, patientMeshes: new BaseMesh[] { patientMesh }, configuredMeshName: patientMesh.Name, includeSecondSite: true);
            Base3DScene baseScene = initialized.BaseScene;
            try
            {
                await UniTask.NextFrame();
                Assert.That(baseScene.MRIManager.SelectedMRI?.Volume, Is.Not.Null, "Automatic cuts require a selected MRI volume.");
                Assert.That(baseScene.MeshManager.ReferenceSurface, Is.Not.Null, "Automatic cuts require a reference surface.");
                Column3D column = baseScene.Columns[0];
                var site = column.Sites[0];
                baseScene.SelectSite(column, site);
                baseScene.AutomaticCutAroundSelectedSite = true;
                Assert.That(baseScene.CutAroundSelectedSite(), Is.True);
                string[] automaticIds = baseScene.Cuts.Select(cut => cut.ID).ToArray();
                Assert.That(automaticIds, Has.Length.EqualTo(3));
                var edited = baseScene.Cuts[0];
                baseScene.SetCutDefinition(edited, CutOrientation.Coronal, true, 0.25f, edited.Normal);
                baseScene.RemoveCutPlane(baseScene.Cuts[1]);
                baseScene.RemoveCutPlane(baseScene.Cuts[1]);
                var added = baseScene.AddCutPlane();

                Column3D second = baseScene.Columns[1];
                var replica = second.Sites.Single(candidate => candidate.Information.FullID == site.Information.FullID);
                replica.State.IsMasked = true;
                baseScene.SelectColumn(second);
                Assert.That(baseScene.SelectedSite, Is.SameAs(site));
                Assert.That(second.SelectedSite, Is.SameAs(replica));
                Assert.That(replica.State.IsMasked, Is.True);

                Ray miss = new(column.transform.position + Vector3.right * 10000, Vector3.right);
                baseScene.ClickOnScene(miss, second);
                replica.State.IsMasked = false;
                baseScene.SelectSite(second, replica);
                Assert.That(column.SelectedSite, Is.SameAs(site));
                Assert.That(baseScene.CutAroundSelectedSite(), Is.False);
                Assert.That(baseScene.Cuts, Is.EqualTo(new[] { edited, added }));
                Assert.That(edited.Position, Is.EqualTo(0.25f));
                Assert.That(edited.Orientation, Is.EqualTo(CutOrientation.Coronal));
                Assert.That(edited.Flip, Is.True);

                var nextSite = column.Sites.First(candidate => candidate != site && !candidate.State.IsMasked);
                baseScene.SelectSite(column, nextSite);
                Assert.That(baseScene.CutAroundSelectedSite(), Is.True);
                Assert.That(baseScene.Cuts.Select(cut => cut.ID), Is.EqualTo(automaticIds));
                Assert.That(baseScene.Cuts.Select(cut => cut.Orientation), Is.EqualTo(new[] { CutOrientation.Axial, CutOrientation.Coronal, CutOrientation.Sagittal }));
                Assert.That(baseScene.Cuts.All(cut => Mathf.Abs(Vector3.Dot(nextSite.transform.localPosition - cut.Point, cut.Normal)) < 0.001f), Is.True);
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        public void CorrelationResultResource_ReplaysExactSitePairValuesAndRejectsTampering()
        {
            using PlayModeSceneScope sourceScope = new("CorrelationResourceSource");
            using PlayModeSceneScope targetScope = new("CorrelationResourceTarget");
            Base3DScene source = CreateBaseScene(sourceScope, "Source");
            Base3DScene target = CreateBaseScene(targetScope, "Target");
            Patient patient = new("Patient", Array.Empty<BaseMesh>(), Array.Empty<MRI>(), Array.Empty<HBP.Core.Data.Site>(), Array.Empty<BaseTagValue>(), string.Empty, "correlation-patient");

            Column3DIEEG CreatePreparedColumn(PlayModeSceneScope scope, Base3DScene scene)
            {
                Column3DIEEG column = CreateColumn<Column3DIEEG>(scope, "IEEG");
                SetAutoProperty(column, "ColumnData", new IEEGColumn("IEEG", new BaseConfiguration(), null, "", null, new DynamicConfiguration(), "correlation-column"));
                var siteObject = new GameObject("A1");
                SceneManager.MoveGameObjectToScene(siteObject, scope.Scene);
                HBP.Core.Object3D.Site site = siteObject.AddComponent<HBP.Core.Object3D.Site>();
                site.Information = new SiteInformation { Patient = patient, Name = "A1" };
                SetAutoProperty(column, "Sites", new List<HBP.Core.Object3D.Site> { site });
                scene.Columns.Add(column);
                return column;
            }

            Column3DIEEG sourceColumn = CreatePreparedColumn(sourceScope, source);
            Column3DIEEG targetColumn = CreatePreparedColumn(targetScope, target);
            HBP.Core.Object3D.Site sourceSite = sourceColumn.Sites.Single();
            HBP.Core.Object3D.Site targetSite = targetColumn.Sites.Single();
            sourceColumn.CorrelationBySitePair[sourceSite] = new Dictionary<HBP.Core.Object3D.Site, float> { [sourceSite] = 0.25f };
            sourceColumn.CorrelationMeanBySitePair[sourceSite] = new Dictionary<HBP.Core.Object3D.Site, float> { [sourceSite] = 0.75f };
            var provenance = new CorrelationProvenance(CorrelationResultSource.Imported, patient.ID, patient.Name, sourceColumn.ColumnData.ID, "correlation-dataset", "Dataset", "correlation-protocol", "Protocol", "correlation-bloc", "Bloc", "correlation-data", "Data", NormalizationType.Trial, 0.025f, true);
            sourceColumn.CorrelationProvenance = provenance;

            CorrelationResultResource captured = CorrelationResultResource.Capture(source);
            byte[] bytes = captured.Encode();
            string reference = CorrelationResultResource.Reference(bytes);
            CorrelationResultResource decoded = CorrelationResultResource.Decode(bytes);
            decoded.ValidateFor(target, new[] { targetSite.Information.FullID });
            decoded.Apply(target);
            Assert.That(targetColumn.CorrelationBySitePair[targetSite][targetSite], Is.EqualTo(0.25f));
            Assert.That(targetColumn.CorrelationMeanBySitePair[targetSite][targetSite], Is.EqualTo(0.75f));
            Assert.That(targetColumn.CorrelationProvenance.Equals(provenance), Is.True);
            Assert.That(CorrelationResultResource.Capture(target).Encode(), Is.EqualTo(bytes));
            Assert.That(CorrelationResultResource.Reference(bytes), Is.EqualTo(reference));
            byte[] tampered = (byte[])bytes.Clone();
            tampered[^1] ^= 1;
            Assert.That(CorrelationResultResource.Reference(tampered), Is.Not.EqualTo(reference));
            tampered[0] ^= 1;
            Assert.Throws<InvalidDataException>(() => CorrelationResultResource.Decode(tampered));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        [TestCase(5)]
        [TestCase(6)]
        [TestCase(7)]
        [TestCase(8)]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeDll")]
        public async Task TriangleMask_SurvivesPreparedMeshOrdering(int scenario)
        {
            bool optimisticRoundTrip = scenario != 0;
            RequireHbpCore();
            using PlayModeTempDirectoryScope temp = new();
            string atlasDirectory = Path.Combine(temp.Path, "data", "Atlases", "MarsAtlas");
            Directory.CreateDirectory(atlasDirectory);
            foreach (string file in AtlasResources.Find("mars").RequiredFiles)
                File.Copy(Path.Combine(Application.dataPath, "Data", "Atlases", "MarsAtlas", file), Path.Combine(atlasDirectory, file));
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope sceneScope = new("TriangleMaskOrdering");
            SingleMesh patientMesh = new("Patient mesh", string.Empty, NativeFixturePath("Meshes", "single_surface.gii"), string.Empty, "sync-mask-mesh");
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, sceneScope, patientMeshes: new BaseMesh[] { patientMesh }, configuredMeshName: patientMesh.Name);
            Base3DScene scene = initialized.BaseScene;
            try
            {
                await scene.PrepareRenderingAsync(CancellationToken.None);
                if (scenario == 6)
                {
                    int[] initialMask = scene.TriangleEraser.VisibilityMask;
                    initialMask[0] = 0;
                    scene.TriangleEraser.ImportVisibility(initialMask);
                }

                using SceneMutationBoundary boundary = new(scene, OriginDevice.Quest);
                PreparedSceneResourceCatalog catalog = new(scene, new string('c', 64));
                SetPrivateField(boundary, "m_ResourceCatalog", catalog);
                UnityAction maskObserver = (UnityAction)Delegate.CreateDelegate(typeof(UnityAction), boundary, typeof(SceneMutationBoundary).GetMethod("ObserveTriangleMask", BindingFlags.Instance | BindingFlags.NonPublic));
                scene.TriangleEraser.OnVisibilityMaskChanged.AddListener(maskObserver);
                int publications = 0;
                OperationId lastProposal = null;
                boundary.OnMutationProposed.AddListener((id, _, _) =>
                {
                    lastProposal = id;
                    publications++;
                });
                SceneId sceneId = new(Guid.NewGuid());
                IncarnationId incarnation = new(Guid.NewGuid());
                OutgoingScheduler scheduler = new(new SessionId(Guid.NewGuid()), sceneId, incarnation, OriginDevice.Quest);
                using QuestMutationDriver driver = new(sceneId, incarnation, boundary, scheduler);
                Mesh3D original = scene.MeshManager.SelectedMesh;
                Mesh3D alternate = scene.MeshManager.Meshes.First(mesh => mesh != original && mesh.IsLoaded);
                SetMeshDisplay Display(Mesh3D mesh) => new(new ResourceId(catalog.MeshReference(mesh)), MutationMeshPart.Both, MutationSurfaceRepresentation.Anatomical);

                ApplyTriangleMask Mask(Mesh3D mesh, int hidden = 0) => new(new TriangleMask(new TopologyId("surface:" + catalog.MeshReference(mesh) + ":both:complete"), mesh.GetSurface(SurfaceRepresentation.Anatomical).NumberOfTriangles, new[] { hidden }));

                if (scenario == 8)
                {
                    int[] originalMask = scene.TriangleEraser.VisibilityMask;
                    SetPrivateField(scene, "m_UpdatingGenerators", true);
                    try
                    {
                        Assert.Throws<InvalidOperationException>(() => driver.ApplyOptimistic(Display(alternate), new OperationId(Guid.NewGuid())));
                        Assert.That(scene.MeshManager.SelectedMesh, Is.SameAs(original));
                        Assert.That(scene.TriangleEraser.VisibilityMask, Is.EqualTo(originalMask));
                        Assert.That(driver.PendingProposalCount, Is.Zero);
                        Assert.That(publications, Is.Zero);
                    }
                    finally
                    {
                        SetPrivateField(scene, "m_UpdatingGenerators", false);
                    }

                    return;
                }

                if (scenario == 7)
                {
                    maskObserver(); // Capture the initial prepared mask before observing local edits.
                    var eraser = scene.TriangleEraser;
                    eraser.IsEnabled = true;
                    Assert.That(eraser.BeginTriangleStroke(), Is.True);
                    Assert.That(eraser.RetouchTriangleStroke(0), Is.True);
                    eraser.FlushTriangleStrokePreview();
                    eraser.EndTriangleStroke();
                    Assert.That(publications, Is.Zero);
                    Assert.That(driver.HasPendingTriangleMask, Is.False);

                    eraser.ApplySelection(false);
                    Assert.That(publications, Is.EqualTo(1));
                    Assert.That(driver.HasPendingTriangleMask, Is.True);
                    var hidden = Mask(original);
                    driver.ReceiveCanonical(sceneId, incarnation, lastProposal, 1, hidden);
                    Assert.That(driver.HasPendingTriangleMask, Is.False);
                    Assert.That(eraser.VisibilityMask[0], Is.Zero);
                    Assert.That(eraser.WillUndoVisibility, Is.True);

                    eraser.CancelLastAction();
                    Assert.That(publications, Is.EqualTo(2));
                    Assert.That(driver.HasPendingTriangleMask, Is.True);
                    var visible = new ApplyTriangleMask(TriangleMask.FromVisibilityMask(hidden.Mask.TopologyId, eraser.VisibilityMask));
                    driver.ReceiveCanonical(sceneId, incarnation, lastProposal, 2, visible);
                    Assert.That(driver.HasPendingTriangleMask, Is.False);
                    Assert.That(eraser.VisibilityMask, Is.All.EqualTo(1));
                    Assert.That(eraser.SelectedCount, Is.EqualTo(1));
                    return;
                }

                OperationId switchId = new(Guid.NewGuid());
                OperationId restoreId = new(Guid.NewGuid());
                OperationId optimisticMaskId = new(Guid.NewGuid());
                if (optimisticRoundTrip)
                {
                    driver.ApplyOptimistic(Display(alternate), switchId);
                    if (scenario == 4)
                    {
                        ApplyTriangleMask mask = Mask(alternate, 1);
                        driver.ApplyOptimistic(mask, optimisticMaskId);
                        Assert.That(scene.TriangleEraser.VisibilityMask, Is.EqualTo(mask.Mask.ToVisibilityMask()));
                    }

                    driver.ApplyOptimistic(Display(original), restoreId);
                }

                if (scenario == 4)
                {
                    driver.ReceiveRejection(restoreId, "unavailable");
                    Assert.That(scene.MeshManager.SelectedMesh, Is.SameAs(alternate));
                    Assert.That(scene.TriangleEraser.VisibilityMask[1], Is.Zero, "Rollback must restore the earlier pending mask exposed by the rejected selection.");
                    driver.ReceiveCanonical(sceneId, incarnation, switchId, 1, Display(alternate));
                    driver.ReceiveCanonical(sceneId, incarnation, optimisticMaskId, 2, Mask(alternate, 1));
                    await scene.PrepareRenderingAsync(CancellationToken.None);
                    Assert.That(scene.TriangleEraser.VisibilityMask[1], Is.Zero);
                    Assert.That(driver.PendingProposalCount, Is.Zero);
                    Assert.That(publications, Is.EqualTo(3));
                    return;
                }

                if (scenario == 6)
                {
                    driver.ReceiveRejection(switchId, "unavailable");
                    driver.ReceiveRejection(restoreId, "unavailable");
                    await scene.PrepareRenderingAsync(CancellationToken.None);
                    Assert.That(scene.MeshManager.SelectedMesh, Is.SameAs(original));
                    Assert.That(scene.TriangleEraser.VisibilityMask[0], Is.Zero, "Rejected selections must preserve nonempty publication masks even at canonical sequence zero.");
                    Assert.That(driver.PendingProposalCount, Is.Zero);
                    Assert.That(publications, Is.EqualTo(2));
                    return;
                }

                driver.ReceiveCanonical(sceneId, incarnation, switchId, 1, Display(alternate));
                ApplyTriangleMask masks = Mask(alternate);
                driver.ReceiveCanonical(sceneId, incarnation, new OperationId(Guid.NewGuid()), 2, masks);
                Assert.That(alternate.GetSurface(SurfaceRepresentation.Anatomical).VisibilityMask[0], Is.EqualTo(1));
                if (!optimisticRoundTrip) Assert.That(scene.TriangleEraser.VisibilityMask[0], Is.Zero);
                Assert.That(alternate.GetSurface(SurfaceRepresentation.Anatomical, simplified: true).VisibilityMask[0], Is.EqualTo(1));
                Assert.That(scene.MeshManager.SelectedMesh, Is.SameAs(optimisticRoundTrip ? original : alternate));
                Assert.That(publications, Is.EqualTo(optimisticRoundTrip ? 2 : 0), "Remote rebuild/mask must not emit proposals.");
                if (optimisticRoundTrip)
                {
                    OperationId laterRestoreId = new(Guid.NewGuid());
                    if (scenario == 3) driver.ApplyOptimistic(Display(original), laterRestoreId);
                    if (scenario == 5) driver.ReceiveCanonical(sceneId, incarnation, new OperationId(Guid.NewGuid()), 3, Display(alternate));
                    // A correction can reference the mesh version preceding the newer mask.
                    MutationCorrection correction = (MutationCorrection)Activator.CreateInstance(typeof(MutationCorrection), BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { sceneId, incarnation, restoreId, scenario == 5 ? 3UL : 1UL, Display(alternate), "stale" }, CultureInfo.InvariantCulture);
                    if (scenario == 2) driver.ReceiveCanonical(sceneId, incarnation, restoreId, 3, Display(original));
                    else driver.ReceiveCorrection(correction);
                    Assert.That(scene.MeshManager.SelectedMesh, Is.SameAs(scenario is 1 or 5 ? alternate : original));
                    if (scenario is 1 or 5) Assert.That(scene.TriangleEraser.VisibilityMask[0], Is.Zero, "Older correction or unchanged original topology must preserve its mask.");
                    if (scenario == 3)
                    {
                        driver.ReceiveRejection(laterRestoreId, "unavailable");
                        Assert.That(scene.MeshManager.SelectedMesh, Is.SameAs(alternate), "Replayed optimistic rollback must use the corrected base.");
                        Assert.That(scene.TriangleEraser.VisibilityMask[0], Is.Zero);
                        OperationId echoedRestoreId = new(Guid.NewGuid());
                        driver.ApplyOptimistic(Display(original), echoedRestoreId);
                        driver.ReceiveCanonical(sceneId, incarnation, echoedRestoreId, 3, Display(original));
                        Assert.That(scene.MeshManager.SelectedMesh, Is.SameAs(original));
                    }

                    Assert.That(driver.PendingProposalCount, Is.Zero);
                    // A genuinely new selection retains the normal eraser reset behavior.
                    driver.ReceiveCanonical(sceneId, incarnation, new OperationId(Guid.NewGuid()), 4, Display(original));
                    driver.ReceiveCanonical(sceneId, incarnation, new OperationId(Guid.NewGuid()), 5, Display(alternate));
                    await scene.PrepareRenderingAsync(CancellationToken.None);
                    Assert.That(scene.TriangleEraser.VisibilityMask.All(value => value == 1), Is.True);
                }
                else
                {
                    await scene.PrepareRenderingAsync(CancellationToken.None);
                    Assert.That(scene.TriangleEraser.VisibilityMask[0], Is.Zero, "Rendering must not reset an already applied mask.");
                    // Invalid topology/count must fail before any geometry or mask mutation.
                    Assert.Throws<InvalidOperationException>(() => boundary.Apply(Mask(original), MutationApplicationOrigin.LocalQuest, new OperationId(Guid.NewGuid())));
                    ApplyTriangleMask wrongCount = new(new TriangleMask(masks.Mask.TopologyId, masks.Mask.TriangleCount + 1, new[] { 0 }));
                    Assert.Throws<InvalidOperationException>(() => driver.ReceiveCanonical(sceneId, incarnation, new OperationId(Guid.NewGuid()), 3, wrongCount));
                    Assert.That(scene.TriangleEraser.VisibilityMask[0], Is.Zero);
                }

                scene.TriangleEraser.OnVisibilityMaskChanged.RemoveListener(maskObserver);
            }
            finally
            {
                await CleanSceneOwnedAnatomy(scene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        public void BasicTimeline_RestoresSynchronizedPlaybackAnchor()
        {
            HBP.Core.Object3D.FMRI resource = new();
            try
            {
                resource.Volumes.Add(new HBP.Core.DLL.Volume());
                FMRITimeline source = new();
                FMRITimeline destination = new();
                source.Update(resource);
                destination.Update(resource);
                source.Step = 2;
                source.IsPlaying = true;
                source.CurrentIndex = 1;
                float anchor = source.CurrentIndexAnchorTime;
                destination.Step = source.Step;
                destination.CurrentIndex = source.CurrentIndex;
                destination.IsPlaying = true;
                destination.ApplySynchronizedClockAnchor(anchor);
                Assert.That(destination.CurrentIndex, Is.EqualTo(source.CurrentIndex));
                Assert.That(destination.CurrentIndexAnchorTime, Is.EqualTo(anchor));
            }
            finally
            {
                resource.Clean();
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeDll")]
        [Category("PreviewSurface.Increment5")]
        public async Task Base3DScene_TriangleEraserToggleControlsGeneratedInvisibleMesh()
        {
            RequireHbpCore();
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("TriangleEraserPreview");
            MRI patientMRI = new("Anatomical MRI", NativeFixturePath("Nifti", "mri_t1.nii"), "runtime-triangle-eraser-mri");
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientMRIs: new[] { patientMRI });
            Base3DScene baseScene = initialized.BaseScene;
            try
            {
                await baseScene.PrepareRenderingAsync(CancellationToken.None);
                DisplayedObjects displayedObjects = GetPrivateField<DisplayedObjects>(baseScene, "m_DisplayedObjects");
                TriangleEraser eraser = baseScene.TriangleEraser;
                baseScene.SceneInformation.CollidersNeedUpdate = false;

                eraser.IsEnabled = true;
                Assert.That(displayedObjects.InvisibleBrain && displayedObjects.InvisibleBrain.activeSelf, Is.False);
                Assert.That(baseScene.SceneInformation.CollidersNeedUpdate, Is.False);

                eraser.SelectTriangle(baseScene.SelectedColumn, 0);
                GameObject preview = displayedObjects.InvisibleBrain;
                Assert.That(preview, Is.Not.Null);
                Assert.That(preview.activeSelf, Is.True);
                Assert.That(preview.GetComponent<MeshFilter>().sharedMesh.GetIndexCount(1), Is.EqualTo(3));
                Assert.That(baseScene.SceneInformation.CollidersNeedUpdate, Is.False);

                eraser.IsEnabled = false;
                Assert.That(preview.activeSelf, Is.False);
                eraser.IsEnabled = true;
                Assert.That(preview.activeSelf, Is.True);
                Assert.That(eraser.SelectedCount, Is.EqualTo(1));

                eraser.ApplySelection(false);
                Assert.That(eraser.VisibilityMask[0], Is.Zero);
                Assert.That(baseScene.SceneInformation.CollidersNeedUpdate, Is.True);
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        public async Task Base3DScene_CleanAsyncDestroysSceneAndGeneratedObjects()
        {
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneModule3DCleanAsync");
            GameObject moduleObject = new("Controlled Module3DMain For CleanAsync");
            moduleObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(moduleObject, scene.Scene);
            Module3DMain module = moduleObject.AddComponent<Module3DMain>();
            SetPrivateField(module, "m_SharedMaterials", CreateSharedMaterials());
            SetPrivateField(module, "m_Scenes", new List<Base3DScene>());
            SetModule3DMainInstance(module);
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene);
            Base3DScene baseScene = initialized.BaseScene;
            DisplayedObjects displayedObjects = GetPrivateField<DisplayedObjects>(baseScene, "m_DisplayedObjects");
            GameObject sceneObject = baseScene.gameObject;
            GameObject columnObject = baseScene.Columns[0].gameObject;
            GameObject brain = displayedObjects.Brain;
            GameObject simplifiedBrain = displayedObjects.SimplifiedBrain;
            baseScene.AddCutPlane();
            GameObject cutObject = displayedObjects.BrainCutMeshes.Single();
            displayedObjects.InstantiateInvisibleMesh(false);
            GameObject invisibleBrain = displayedObjects.InvisibleBrain;

            Assert.That(sceneObject, Is.Not.Null);
            Assert.That(columnObject, Is.Not.Null);
            Assert.That(brain, Is.Not.Null);
            Assert.That(simplifiedBrain, Is.Not.Null);
            Assert.That(cutObject, Is.Not.Null);
            Assert.That(invisibleBrain, Is.Not.Null);

            await baseScene.CleanAsync();
            await UniTask.Yield();

            Assert.That(sceneObject == null, Is.True);
            Assert.That(columnObject == null, Is.True);
            Assert.That(brain == null, Is.True);
            Assert.That(simplifiedBrain == null, Is.True);
            Assert.That(cutObject == null, Is.True);
            Assert.That(invisibleBrain == null, Is.True);
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("NativeMigration")]
        [Category("HbpCoreOnly")]
        public async Task Base3DScene_RepeatedInitializeCutCleanAndSceneReloadCyclesReleaseGeneratedObjects()
        {
            if (!HbpCoreRuntime.TryGetVersion(out _, out string error))
            {
                Assert.Ignore($"hbp_core is not installed: {error}");
            }

            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            PersistentDataManager.UserPreferences.Visualization._3D.AutomaticEEGUpdate = false;

            const int cycleCount = 3;
            for (int cycle = 0; cycle < cycleCount; ++cycle)
            {
                using (PlayModeSceneScope scene = new($"Module3DSceneReloadCycle{cycle}"))
                {
                    CreateRuntimeModule3DMain(scene, $"Controlled Module3DMain Cycle {cycle}");
                    string patientSuffix = cycle % 2 == 0 ? "alpha" : "beta";
                    var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene, patientSuffix: patientSuffix);
                    Base3DScene baseScene = initialized.BaseScene;
                    Column3D column = baseScene.Columns.Single();
                    GameObject sceneObject = baseScene.gameObject;
                    GameObject columnObject = column.gameObject;

                    baseScene.AddCutPlane();
                    await WaitForConditionAsync(() => baseScene.Cuts.Count == 1 && column.CutTextures.CutGenerators.Count == 1 && !baseScene.SceneInformation.CutsNeedUpdate && !baseScene.SceneInformation.BaseCutTexturesNeedUpdate, $"cut update in reload cycle {cycle}", () => FormatCutUpdateDiagnostics(baseScene, column));

                    GameObject cutObject = GetPrivateField<DisplayedObjects>(baseScene, "m_DisplayedObjects").BrainCutMeshes.Single();
                    await baseScene.CleanAsync();
                    await UniTask.Yield();

                    Assert.That(sceneObject == null, Is.True, $"scene object in cycle {cycle}");
                    Assert.That(columnObject == null, Is.True, $"column object in cycle {cycle}");
                    Assert.That(cutObject == null, Is.True, $"cut object in cycle {cycle}");
                }

                await UniTask.Yield();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        [Category("PlayMode.Module3DScene")]
        [Category("MeshScene.ConfigurationRegression")]
        public async Task Base3DScene_OpeningWithSavedCutOwnsAndReleasesCutMeshes(bool prefabHasMesh)
        {
            using PlayModeTempDirectoryScope temp = new();
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scope = new("Module3DSceneSavedCutOpening");
            Project project = CreateMinimalAnatomicProject();
            Base3DScene baseScene = CreateRuntimeBase3DScene(scope);
            DisplayedObjects displayed = GetPrivateField<DisplayedObjects>(baseScene, "m_DisplayedObjects");
            MeshFilter prefabFilter = GetPrivateField<GameObject>(displayed, "m_CutPrefab").GetComponent<MeshFilter>();
            if (!prefabHasMesh)
            {
                UnityEngine.Object.Destroy(prefabFilter.sharedMesh);
                prefabFilter.sharedMesh = null;
            }

            Mesh prefabMesh = prefabFilter.sharedMesh;
            Visualization visualization = project.Visualizations.Single();
            visualization.Configuration.Cuts = new List<HBP.Core.Data.Cut> { new("saved-cut", Vector3.up, CutOrientation.Coronal, true, 0.5f) };
            Mesh savedMesh = null;
            Mesh addedMesh = null;
            try
            {
                baseScene.Initialize(visualization);
                await baseScene.InitializeAsync(visualization, (_, _, _) => { }, CancellationToken.None);
                await baseScene.CompleteInitializationAsync(() =>
                {
                    WireRuntimeCameraGraph(baseScene);
                    EnsureRuntimeSiteConfigurations(baseScene);
                    foreach (Column3D column in baseScene.Columns)
                    foreach (HBP.Core.Object3D.Site site in column.Sites)
                        column.ColumnData.BaseConfiguration.ConfigurationBySite[site.Information.FullID] = site.Configuration;
                }, null, CancellationToken.None);

                Assert.That(baseScene.Cuts, Has.Count.EqualTo(1));
                var savedCut = baseScene.Cuts.Single();
                Assert.That(savedCut.ID, Is.EqualTo("saved-cut"));
                Assert.That(savedCut.Normal, Is.EqualTo(Vector3.up));
                Assert.That(savedCut.Orientation, Is.EqualTo(CutOrientation.Coronal));
                Assert.That(savedCut.Flip, Is.True);
                Assert.That(savedCut.Position, Is.EqualTo(0.5f));
                savedMesh = displayed.BrainCutMeshes.Single().GetComponent<MeshFilter>().sharedMesh;
                Assert.That(savedMesh, Is.Not.Null);
                Assert.That(savedMesh, Is.Not.SameAs(prefabMesh));

                var addedCut = baseScene.AddCutPlane();
                addedMesh = displayed.BrainCutMeshes.Last().GetComponent<MeshFilter>().sharedMesh;
                Assert.That(addedMesh, Is.Not.Null);
                Assert.That(addedMesh, Is.Not.SameAs(savedMesh));
                Assert.That(addedMesh, Is.Not.SameAs(prefabMesh));
                baseScene.RemoveCutPlane(addedCut);
                await UniTask.NextFrame();
                Assert.That(addedMesh == null, Is.True, "Removing a cut must release its mesh.");
                Assert.That(savedMesh != null, Is.True, "Removing another cut must preserve the saved cut mesh.");
                Assert.That(prefabFilter.sharedMesh, Is.SameAs(prefabMesh));
                if (prefabHasMesh) Assert.That(prefabMesh != null, Is.True);
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }

            await UniTask.NextFrame();
            Assert.That(savedMesh == null, Is.True, "Closing the scene must release the saved cut mesh.");
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        [Category("MeshScene.ConfigurationRegression")]
        public async Task Base3DScene_LoadAndSaveConfigurationRoundTripsInitializedSceneState()
        {
            using PlayModeTempDirectoryScope temp = new();
            string atlasDirectory = Path.Combine(temp.Path, "data", "Atlases", "MarsAtlas");
            Directory.CreateDirectory(atlasDirectory);
            foreach (string file in AtlasResources.Find("mars").RequiredFiles)
                File.Copy(Path.Combine(Application.dataPath, "Data", "Atlases", "MarsAtlas", file), Path.Combine(atlasDirectory, file));
            using SyntheticMNIScope mni = new(temp);
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneModule3DConfigurationRoundTrip");
            var initialized = await InitializeSyntheticAnatomicSceneAsync(temp, scene);
            Base3DScene baseScene = initialized.BaseScene;
            try
            {
                Visualization visualization = initialized.Visualization;
                Vector3 firstViewPosition = new(12, 34, 56);
                Quaternion firstViewRotation = Quaternion.Euler(10, 20, 30);
                Vector3 firstViewTarget = new(1, 2, 3);
                Vector3 secondViewPosition = new(-12, 24, 72);
                Quaternion secondViewRotation = Quaternion.Euler(40, 50, 60);
                Vector3 secondViewTarget = new(4, 5, 6);

                visualization.Configuration = new VisualizationConfiguration(ColorType.Grayscale, ColorType.Hot, ColorType.Winter, MeshPart.Right, "MNI White matter", "MNI", string.Empty, true, true, 0.42f, true, true, true, true, 1.75f, 0.2f, 0.8f, CameraControl.Orbital, new[] { new HBP.Core.Data.Cut(new Vector3(0, 1, 0), CutOrientation.Coronal, true, 0.25f) }, new[]
                {
                    new View(firstViewPosition, firstViewRotation, firstViewTarget),
                    new View(secondViewPosition, secondViewRotation, secondViewTarget)
                }, Enumerable.Empty<RegionOfInterest>());

                baseScene.LoadConfiguration(false);

                Assert.That(baseScene.CutColor, Is.EqualTo(ColorType.Hot));
                Assert.That(baseScene.Colormap, Is.EqualTo(ColorType.Winter));
                Assert.That(baseScene.MeshManager.MeshPartToDisplay, Is.EqualTo(MeshPart.Right));
                Assert.That(baseScene.EdgeMode, Is.True);
                Assert.That(baseScene.IsBrainTransparent, Is.True);
                Assert.That(baseScene.StrongCuts, Is.True);
                Assert.That(baseScene.HideBlacklistedSites, Is.True);
                Assert.That(baseScene.ShowAllSites, Is.True);
                Assert.That(baseScene.AutomaticCutAroundSelectedSite, Is.True);
                Assert.That(baseScene.SiteGain, Is.EqualTo(1.75f));
                Assert.That(baseScene.MRIManager.MRICalMinFactor, Is.EqualTo(0.2f));
                Assert.That(baseScene.MRIManager.MRICalMaxFactor, Is.EqualTo(0.8f));
                Assert.That(baseScene.CameraType, Is.EqualTo(CameraControl.Orbital));
                Assert.That(baseScene.Cuts, Has.Count.EqualTo(1));
                Assert.That(baseScene.Cuts[0].Orientation, Is.EqualTo(CutOrientation.Coronal));
                Assert.That(baseScene.Cuts[0].Flip, Is.True);
                Assert.That(baseScene.Cuts[0].Position, Is.EqualTo(0.25f));
                Assert.That(baseScene.ViewLineNumber, Is.EqualTo(2));
                AssertVectorApproximately(baseScene.Columns[0].Views[0].LocalCameraPosition, firstViewPosition);
                AssertVectorApproximately(baseScene.Columns[0].Views[0].LocalCameraRotation.eulerAngles, firstViewRotation.eulerAngles);
                AssertVectorApproximately(baseScene.Columns[0].Views[0].LocalCameraTarget, firstViewTarget);
                AssertVectorApproximately(baseScene.Columns[0].Views[1].LocalCameraPosition, secondViewPosition);
                AssertVectorApproximately(baseScene.Columns[0].Views[1].LocalCameraRotation.eulerAngles, secondViewRotation.eulerAngles);
                AssertVectorApproximately(baseScene.Columns[0].Views[1].LocalCameraTarget, secondViewTarget);

                string selectedImplantationName = baseScene.ImplantationManager.SelectedImplantation.Name;
                baseScene.SaveConfiguration();

                Assert.That(visualization.Configuration.MeshName, Is.EqualTo("MNI White matter"));
                Assert.That(visualization.Configuration.MRIName, Is.EqualTo("MNI"));
                Assert.That(visualization.Configuration.ImplantationName, Is.EqualTo(selectedImplantationName));
                Assert.That(visualization.Configuration.Cuts, Has.Count.EqualTo(1));
                Assert.That(visualization.Configuration.Views, Has.Count.EqualTo(2));
                AssertVectorApproximately(visualization.Configuration.Views[1].Position.ToVector3(), secondViewPosition);
            }
            finally
            {
                await CleanSceneOwnedAnatomy(baseScene);
            }
        }

        [Test]
        [Category("PlayMode.Module3DScene")]
        public async Task Base3DScene_InitializeAsync_WhenMNIIsUnavailableThrowsControlledException()
        {
            if (Object3DManager.MNI.IsLoaded)
            {
                Assert.Ignore("MNI objects are already loaded in this editor session; the positive InitializeAsync fixture is tracked separately.");
            }

            using PlayModeTempDirectoryScope temp = new();
            using PlayModeApplicationStateScope appState = new(temp.Path);
            using PlayModePersistentDataScope persistentData = new(temp.Path);
            using PlayModeSceneScope scene = new("Module3DSceneModule3DInitializeMNIUnavailable");
            Project project = PlayModeProjectHarness.CreateAndLoadCompleteProject();
            Base3DScene baseScene = CreateBaseScene(scene, "Initialize MNI Unavailable Scene");
            Visualization visualization = project.Visualizations.Single();
            baseScene.Initialize(visualization);

            System.Exception exception = await AsyncPlayModeTestUtilities.CaptureExceptionAsync(async () => { await baseScene.InitializeAsync(visualization, NoProgress, CancellationToken.None); });

            Assert.That(exception, Is.TypeOf<CanNotLoadMNI>());
            Assert.That(scene.Scene.isLoaded, Is.True);
        }

        private static T CreateColumn<T>(PlayModeSceneScope scene, string name) where T : Column3D
        {
            GameObject columnObject = new(name);
            columnObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(columnObject, scene.Scene);
            T column = columnObject.AddComponent<T>();
            SetPrivateField(column, "m_SharedMaterials", CreateSharedMaterials());
            return column;
        }

        private static Base3DScene CreateBaseScene(PlayModeSceneScope scene, string name)
        {
            GameObject sceneObject = new(name);
            sceneObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(sceneObject, scene.Scene);
            Base3DScene content = sceneObject.AddComponent<Base3DScene>();
            DesktopScenePresentation presentation = sceneObject.AddComponent<DesktopScenePresentation>();
            SetPrivateField(presentation, "m_Scene", content);
            SetPrivateField(content, "m_DesktopPresentation", presentation);
            return content;
        }

        private static LineRenderer CreateLineRenderer(PlayModeSceneScope scene, string name)
        {
            GameObject lineObject = new(name);
            lineObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(lineObject, scene.Scene);
            return lineObject.AddComponent<LineRenderer>();
        }

        private static View3D CreateView(PlayModeSceneScope scene, string name)
        {
            GameObject viewObject = new(name);
            viewObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(viewObject, scene.Scene);
            return viewObject.AddComponent<View3D>();
        }

        private static View3D CreateControlledView(PlayModeSceneScope scene, string name, out Camera3D camera3D, out Camera camera)
        {
            GameObject viewObject = new(name);
            viewObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(viewObject, scene.Scene);
            GameObject cameraObject = new(name + " Camera");
            cameraObject.transform.SetParent(viewObject.transform, false);

            View3D view = viewObject.AddComponent<View3D>();
            camera3D = cameraObject.AddComponent<Camera3D>();
            camera = cameraObject.AddComponent<Camera>();
            SetPrivateField(view, "m_Camera3D", camera3D);
            SetPrivateField(camera3D, "m_Camera", camera);
            SetPrivateField(camera3D, "m_AssociatedView", view);
            SetPrivateField(camera3D, "m_MinDistance", 10.0f);
            SetPrivateField(camera3D, "m_MaxDistance", 200.0f);
            SetPrivateField(camera3D, "m_StartDistance", 100.0f);
            SetPrivateField(camera3D, "m_OriginalTarget", Vector3.zero);
            SetPrivateField(camera3D, "m_OriginalRotationEuler", new Vector3(0, 100, 90));
            return view;
        }

        private static Base3DScene CreateRuntimeBase3DScene(PlayModeSceneScope scene)
        {
            GameObject sceneObject = new("Runtime Scene 3D");
            sceneObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(sceneObject, scene.Scene);

            Base3DScene baseScene = sceneObject.AddComponent<Base3DScene>();
            DesktopScenePresentation presentation = sceneObject.AddComponent<DesktopScenePresentation>();
            SetPrivateField(presentation, "m_Scene", baseScene);
            SetPrivateField(baseScene, "m_DesktopPresentation", presentation);
            MeshManager meshManager = CreateManager<MeshManager>(sceneObject, "MeshManager", baseScene);
            MRIManager mriManager = CreateManager<MRIManager>(sceneObject, "MRIManager", baseScene);
            ImplantationManager implantationManager = CreateManager<ImplantationManager>(sceneObject, "ImplantationManager", baseScene);
            TriangleEraser triangleEraser = CreateManager<TriangleEraser>(sceneObject, "TriangleEraser", baseScene);
            AtlasManager atlasManager = CreateManager<AtlasManager>(sceneObject, "AtlasManager", baseScene);
            FMRIManager fmriManager = CreateManager<FMRIManager>(sceneObject, "FMRIManager", baseScene);
            ROIManager roiManager = CreateManager<ROIManager>(sceneObject, "ROIManager", baseScene);
            DisplayedObjects displayedObjects = CreateDisplayedObjects(sceneObject, baseScene);

            foreach (Component manager in new Component[] { meshManager, mriManager, implantationManager, triangleEraser, atlasManager, fmriManager, roiManager })
            {
                SetPrivateField(manager, "m_DisplayedObjects", displayedObjects);
            }

            Transform columnsContainer = new GameObject("Columns").transform;
            columnsContainer.SetParent(sceneObject.transform, false);
            SetPrivateField(baseScene, "m_MeshManager", meshManager);
            SetPrivateField(baseScene, "m_MRIManager", mriManager);
            SetPrivateField(baseScene, "m_ImplantationManager", implantationManager);
            SetPrivateField(baseScene, "m_TriangleEraser", triangleEraser);
            SetPrivateField(baseScene, "m_AtlasManager", atlasManager);
            SetPrivateField(baseScene, "m_FMRIManager", fmriManager);
            SetPrivateField(baseScene, "m_ROIManager", roiManager);
            SetPrivateField(baseScene, "m_DisplayedObjects", displayedObjects);
            SetPrivateField(baseScene, "m_ColumnsContainer", columnsContainer);
            SetPrivateField(baseScene, "m_Column3DAnatomyPrefab", CreateAnatomyColumnPrefab(sceneObject));

            sceneObject.SetActive(true);
            return baseScene;
        }

        private static async Task<(Project Project, Base3DScene BaseScene, Visualization Visualization, List<string> LoadingMessages)> InitializeSyntheticAnatomicSceneAsync(PlayModeTempDirectoryScope temp, PlayModeSceneScope scene, int anatomyColumnCount = 1, string patientSuffix = "alpha", IEnumerable<MRI> patientMRIs = null, IEnumerable<BaseMesh> patientMeshes = null, string configuredMeshName = null, string configuredMRIName = null, int patientCount = 1, bool includeSecondSite = false)
        {
            Project project = CreateMinimalAnatomicProject(anatomyColumnCount, patientSuffix, patientMRIs, patientMeshes, patientCount, includeSecondSite);
            Base3DScene baseScene = CreateRuntimeBase3DScene(scene);
            Visualization visualization = project.Visualizations.Single();
            visualization.Configuration.MeshName = configuredMeshName;
            visualization.Configuration.MRIName = configuredMRIName;
            List<string> loadingMessages = new();

            baseScene.Initialize(visualization);
            await baseScene.InitializeAsync(visualization, (progress, duration, text) => loadingMessages.Add(text.ToString()), CancellationToken.None);
            baseScene.FinalizeInitialization();
            WireRuntimeCameraGraph(baseScene);
            EnsureRuntimeSiteConfigurations(baseScene);
            EnsureRuntimeCutColorSchemes(baseScene);
            baseScene.SceneInformation.GeometryNeedsUpdate = true;

            return (project, baseScene, visualization, loadingMessages);
        }

        private static void EnsureRuntimeCutColorSchemes(Base3DScene baseScene)
        {
            foreach (Column3D column in baseScene.Columns)
            {
                column.CutTextures.ResetColorSchemes(baseScene.Colormap, baseScene.CutColor);
            }
        }

        private static void EnsureRuntimeSiteConfigurations(Base3DScene baseScene)
        {
            foreach (Column3D column in baseScene.Columns)
            {
                foreach (HBP.Core.Object3D.Site site in column.Sites)
                {
                    site.State ??= new HBP.Core.Object3D.SiteState();
                    site.Configuration ??= new SiteConfiguration();
                    site.Configuration.Labels ??= Array.Empty<string>();
                }
            }
        }

        private static void WireRuntimeCameraGraph(Base3DScene baseScene)
        {
            foreach (Column3D column in baseScene.Columns)
            {
                foreach (View3D view in column.Views)
                {
                    Camera3D camera3D = GetPrivateField<Camera3D>(view, "m_Camera3D");
                    SetPrivateField(camera3D, "m_AssociatedScene", baseScene);
                    SetPrivateField(camera3D, "m_AssociatedColumn", column);
                    SetPrivateField(camera3D, "m_AssociatedView", view);
                    SetPrivateField(camera3D, "m_OriginalTarget", baseScene.MeshManager.SelectedMesh.Both.Center);
                    SetPrivateField(camera3D, "m_OriginalRotationEuler", camera3D.transform.localEulerAngles);
                }
            }
        }

        private static T CreateManager<T>(GameObject parent, string name, Base3DScene baseScene) where T : Component
        {
            GameObject managerObject = new(name);
            managerObject.transform.SetParent(parent.transform, false);
            T manager = managerObject.AddComponent<T>();
            SetPrivateField(manager, "m_Scene", baseScene);
            return manager;
        }

        private static DisplayedObjects CreateDisplayedObjects(GameObject parent, Base3DScene baseScene)
        {
            GameObject displayedObject = new("DisplayedObjects");
            displayedObject.transform.SetParent(parent.transform, false);
            DisplayedObjects displayedObjects = displayedObject.AddComponent<DisplayedObjects>();

            Transform brains = new GameObject("Brains").transform;
            Transform cuts = new GameObject("Cuts").transform;
            Transform sites = new GameObject("Sites").transform;
            Transform rois = new GameObject("ROIs").transform;
            brains.SetParent(displayedObject.transform, false);
            cuts.SetParent(displayedObject.transform, false);
            sites.SetParent(displayedObject.transform, false);
            rois.SetParent(displayedObject.transform, false);

            SetPrivateField(displayedObjects, "m_Scene", baseScene);
            SetPrivateField(displayedObjects, "m_BrainSurfaceMeshesParent", brains);
            SetPrivateField(displayedObjects, "m_BrainCutMeshesParent", cuts);
            SetPrivateField(displayedObjects, "m_SitesMeshesParent", sites);
            SetPrivateField(displayedObjects, "m_ROIParent", rois);
            SetPrivateField(displayedObjects, "m_BrainPrefab", CreateMeshPrefab("Brain Prefab"));
            SetPrivateField(displayedObjects, "m_SimplifiedBrainPrefab", CreateMeshPrefab("Simplified Brain Prefab"));
            SetPrivateField(displayedObjects, "m_InvisibleBrainPrefab", CreateMeshPrefab("Invisible Brain Prefab"));
            SetPrivateField(displayedObjects, "m_CutPrefab", CreateMeshPrefab("Cut Prefab"));
            SetPrivateField(displayedObjects, "m_SitePrefab", CreateSitePrefab());
            SetPrivateField(displayedObjects, "m_ROIPrefab", CreateROIPrefab());
            return displayedObjects;
        }

        private static GameObject CreateAnatomyColumnPrefab(GameObject parent)
        {
            GameObject columnObject = new("Anatomy Column Prefab");
            columnObject.SetActive(false);
            columnObject.transform.SetParent(parent.transform, false);
            Column3DAnatomy column = columnObject.AddComponent<Column3DAnatomy>();
            SetPrivateField(column, "m_SharedMaterials", CreateSharedMaterials());
            Transform brains = new GameObject("Brains").transform;
            Transform cuts = new GameObject("Cuts").transform;
            Transform sites = new GameObject("Sites").transform;
            Transform views = new GameObject("Views").transform;
            brains.SetParent(columnObject.transform, false);
            cuts.SetParent(columnObject.transform, false);
            sites.SetParent(columnObject.transform, false);
            views.SetParent(columnObject.transform, false);
            SetPrivateField(column, "m_BrainSurfaceMeshesParent", brains);
            SetPrivateField(column, "m_CutMeshesParent", cuts);
            SetPrivateField(column, "m_SitesMeshesParent", sites);
            SetPrivateField(column, "m_ViewsParent", views);
            SetPrivateField(parent.GetComponent<DesktopScenePresentation>(), "m_ViewPrefab", CreateRuntimeViewPrefab(parent));
            return columnObject;
        }

        private static GameObject CreateRuntimeViewPrefab(GameObject parent)
        {
            GameObject viewObject = new("View Prefab");
            viewObject.SetActive(false);
            viewObject.transform.SetParent(parent.transform, false);
            View3D view = viewObject.AddComponent<View3D>();
            GameObject cameraObject = new("Camera");
            cameraObject.transform.SetParent(viewObject.transform, false);
            Camera3D camera3D = cameraObject.AddComponent<Camera3D>();
            Camera camera = cameraObject.AddComponent<Camera>();
            HBPEdgeCameraSettings edgeSettings = cameraObject.AddComponent<HBPEdgeCameraSettings>();

            SetPrivateField(view, "m_Camera3D", camera3D);
            SetPrivateField(camera3D, "m_Camera", camera);
            SetPrivateField(camera3D, "m_EdgeSettings", edgeSettings);
            SetPrivateField(camera3D, "m_AssociatedView", view);
            SetPrivateField(camera3D, "m_CircleX", CreateLineRendererObject("Circle X", cameraObject));
            SetPrivateField(camera3D, "m_CircleY", CreateLineRendererObject("Circle Y", cameraObject));
            SetPrivateField(camera3D, "m_CircleZ", CreateLineRendererObject("Circle Z", cameraObject));
            SetPrivateField(camera3D, "m_CutCircle", CreateLineRendererObject("Cut Circle", cameraObject));
            SetPrivateField(camera3D, "m_CutCross1", CreateLineRendererObject("Cut Cross 1", cameraObject));
            SetPrivateField(camera3D, "m_CutCross2", CreateLineRendererObject("Cut Cross 2", cameraObject));
            return viewObject;
        }

        private static LineRenderer CreateLineRendererObject(string name, GameObject parent)
        {
            GameObject lineObject = new(name);
            lineObject.transform.SetParent(parent.transform, false);
            return lineObject.AddComponent<LineRenderer>();
        }

        private static GameObject CreateMeshPrefab(string name)
        {
            GameObject prefab = new(name);
            prefab.SetActive(false);
            prefab.AddComponent<MeshFilter>().sharedMesh = new Mesh();
            prefab.AddComponent<MeshRenderer>();
            prefab.AddComponent<MeshCollider>();
            return prefab;
        }

        private static GameObject CreateSitePrefab()
        {
            GameObject prefab = CreateMeshPrefab("Site Prefab");
            prefab.AddComponent<HBP.Core.Object3D.Site>();
            return prefab;
        }

        private static GameObject CreateROIPrefab()
        {
            GameObject prefab = new("ROI Prefab");
            prefab.SetActive(false);
            ROI roi = prefab.AddComponent<ROI>();
            GameObject spherePrefab = CreateROISpherePrefab();
            spherePrefab.transform.SetParent(prefab.transform, false);
            SetPrivateField(roi, "m_SpherePrefab", spherePrefab);
            return prefab;
        }

        private static GameObject CreateROISpherePrefab()
        {
            GameObject spherePrefab = CreateMeshPrefab("ROI Sphere Prefab");
            spherePrefab.AddComponent<SphereCollider>();
            var sphere = spherePrefab.AddComponent<HBP.Data.Module3D.Sphere>();
            SetPrivateField(sphere, "m_SharedMaterials", CreateSharedMaterials());
            return spherePrefab;
        }

        private static void CreateRuntimeModule3DMain(PlayModeSceneScope scene, string name)
        {
            GameObject moduleObject = new(name);
            moduleObject.SetActive(false);
            SceneManager.MoveGameObjectToScene(moduleObject, scene.Scene);
            Module3DMain module = moduleObject.AddComponent<Module3DMain>();
            SetPrivateField(module, "m_SharedMaterials", CreateSharedMaterials());
            SetModule3DMainInstance(module);
        }

        private static ROI CreateRuntimeROI(PlayModeSceneScope scene, string name)
        {
            GameObject roiObject = new(name);
            SceneManager.MoveGameObjectToScene(roiObject, scene.Scene);
            ROI roi = roiObject.AddComponent<ROI>();
            SetPrivateField(roi, "m_SpherePrefab", CreateROISpherePrefab());
            return roi;
        }

        private static HBP.Core.Object3D.Site CreateRuntimeSite(PlayModeSceneScope scene, string name, Vector3 position)
        {
            GameObject siteObject = new(name);
            SceneManager.MoveGameObjectToScene(siteObject, scene.Scene);
            HBP.Core.Object3D.Site site = siteObject.AddComponent<HBP.Core.Object3D.Site>();
            Patient patient = new("roi-test-patient", Array.Empty<BaseMesh>(), Array.Empty<MRI>(), Array.Empty<HBP.Core.Data.Site>(), Array.Empty<BaseTagValue>(), string.Empty, "roi-test-patient");
            site.Information = new SiteInformation
            {
                Patient = patient,
                Name = name,
                Index = 0,
                DefaultPosition = position
            };
            site.State = new SiteState();
            site.Configuration = new SiteConfiguration();
            return site;
        }

        private static SharedMaterials CreateSharedMaterials()
        {
            SharedMaterials sharedMaterials = ScriptableObject.CreateInstance<SharedMaterials>();
            SetAutoProperty(sharedMaterials.ROI, "Normal", CreateTestMaterial(Color.gray));
            SetAutoProperty(sharedMaterials.ROI, "Selected", CreateTestMaterial(Color.yellow));
            SetAutoProperty(sharedMaterials.Site, "Basic", CreateTestMaterial(Color.white));
            SetAutoProperty(sharedMaterials.Site, "Positive", CreateSiteMaterial(Color.red, Color.magenta));
            SetAutoProperty(sharedMaterials.Site, "Negative", CreateSiteMaterial(Color.blue, Color.cyan));
            SetAutoProperty(sharedMaterials.Site, "Blacklisted", CreateSiteMaterial(Color.black, Color.gray));
            SetAutoProperty(sharedMaterials.Site, "Source", CreateSiteMaterial(Color.green, Color.yellow));
            SetAutoProperty(sharedMaterials.Site, "NotASource", CreateSiteMaterial(Color.white, Color.gray));
            return sharedMaterials;
        }

        private static SiteMaterial CreateSiteMaterial(Color normalColor, Color highlightedColor)
        {
            SiteMaterial siteMaterial = new();
            SetAutoProperty(siteMaterial, "Normal", CreateTestMaterial(normalColor));
            SetAutoProperty(siteMaterial, "Highlighted", CreateTestMaterial(highlightedColor));
            return siteMaterial;
        }

        private static Material CreateTestMaterial(Color color)
        {
            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Standard");
            Assert.That(shader, Is.Not.Null, "A built-in shader is required to create runtime test materials.");
            Material material = new(shader);
            material.color = color;
            return material;
        }

        private static Project CreateMinimalAnatomicProject(int anatomyColumnCount = 1, string patientSuffix = "alpha", IEnumerable<MRI> patientMRIs = null, IEnumerable<BaseMesh> patientMeshes = null, int patientCount = 1, bool includeSecondSite = false)
        {
            HBP.Core.Data.Site site = new($"module3d-scene-site-{patientSuffix}", new[] { new Coordinate("MNI", new Vector3(1, 2, 3), $"module3d-scene-coordinate-{patientSuffix}") }, Array.Empty<BaseTagValue>(), $"module3d-scene-site-{patientSuffix}");
            List<HBP.Core.Data.Site> sites = new() { site };
            if (includeSecondSite)
                sites.Add(new HBP.Core.Data.Site($"module3d-scene-site-{patientSuffix}-2", new[] { new Coordinate("MNI", new Vector3(1.25f, 2.25f, 3.25f), $"module3d-scene-coordinate-{patientSuffix}-2") }, Array.Empty<BaseTagValue>(), $"module3d-scene-site-{patientSuffix}-2"));
            Patient patient = new($"module3d-scene-patient-{patientSuffix}", patientMeshes ?? Array.Empty<BaseMesh>(), patientMRIs ?? Array.Empty<MRI>(), sites, Array.Empty<BaseTagValue>(), string.Empty, $"module3d-scene-patient-{patientSuffix}");
            List<Patient> patients = patientCount > 0 ? new() { patient } : new();
            for (int index = 1; index < patientCount; ++index)
            {
                patients.Add(new Patient($"module3d-scene-patient-{patientSuffix}-{index}", Array.Empty<BaseMesh>(), Array.Empty<MRI>(), Array.Empty<HBP.Core.Data.Site>(), Array.Empty<BaseTagValue>(), string.Empty, $"module3d-scene-patient-{patientSuffix}-{index}"));
            }

            List<Column> columns = Enumerable.Range(0, anatomyColumnCount).Select(index => (Column)new AnatomicColumn($"module3d-scene-anatomy-{index}", new BaseConfiguration(), new AnatomicConfiguration($"module3d-scene-anatomy-config-{index}"), $"module3d-scene-column-anatomy-{index}")).ToList();
            Visualization visualization = new($"module3d-scene-visualization-{patientSuffix}", patients, columns, new VisualizationConfiguration(), $"module3d-scene-visualization-{patientSuffix}");
            Project project = new($"module3d-scene-project-{patientSuffix}", new HBP.Core.Data.ProjectPreferences("module3d-scene-test", $"module3d-scene-project-preferences-{patientSuffix}"), patients, Array.Empty<Group>(), Array.Empty<Dataset>(), new[] { visualization });
            ApplicationState.LoadedProject = project;
            return project;
        }

        private static T GetPrivateField<T>(object target, string fieldName)
        {
            FieldInfo field = FindField(target.GetType(), fieldName);
            return (T)field.GetValue(target);
        }

        private static void AssertVectorApproximately(Vector3 actual, Vector3 expected, float tolerance = 0.0001f)
        {
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(tolerance), $"Expected {expected} but was {actual}");
        }

        private static void SetPrivateField<T>(T target, string fieldName, object value)
        {
            FieldInfo field = FindField(target.GetType(), fieldName);
            field.SetValue(target, value);
        }

        private static void SetAutoProperty<T>(T target, string propertyName, object value)
        {
            FieldInfo field = FindField(target.GetType(), $"<{propertyName}>k__BackingField");
            field.SetValue(target, value);
        }

        private static FieldInfo FindField(System.Type type, string fieldName)
        {
            while (type != null)
            {
                FieldInfo field = type.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
                if (field != null) return field;
                type = type.BaseType;
            }

            Assert.Fail($"Missing field {fieldName}");
            return null;
        }

        private static void NoProgress(float progress, float duration, LoadingText text)
        {
        }

        private static async Task WaitForConditionAsync(Func<bool> condition, string description, Func<string> diagnostics = null, int maxFrames = 120)
        {
            for (int frame = 0; frame < maxFrames; ++frame)
            {
                if (condition())
                {
                    return;
                }

                await UniTask.Delay(10);
            }

            string message = $"Timed out while waiting for {description}.";
            if (diagnostics != null)
            {
                message += $" {diagnostics()}";
            }

            Assert.Fail(message);
        }

        private static string FormatCutUpdateDiagnostics(Base3DScene baseScene, Column3D column)
        {
            return $"Cuts={baseScene.Cuts.Count}, CutGeometryGenerators={baseScene.CutGeometryGenerators.Count}, " + $"CutGenerators={column.CutTextures.CutGenerators.Count}, BaseTextures={column.CutTextures.BaseBrainCutTextures.Count}, " + $"BrainCutMeshes={column.BrainCutMeshes.Count}, GeometryNeedsUpdate={baseScene.SceneInformation.GeometryNeedsUpdate}, " + $"CutsNeedUpdate={baseScene.SceneInformation.CutsNeedUpdate}, BaseCutTexturesNeedUpdate={baseScene.SceneInformation.BaseCutTexturesNeedUpdate}, " + $"FunctionalCutTexturesNeedUpdate={baseScene.SceneInformation.FunctionalCutTexturesNeedUpdate}, GUICutTexturesNeedUpdate={baseScene.SceneInformation.GUICutTexturesNeedUpdate}, " + $"FunctionalSurfaceNeedsUpdate={baseScene.SceneInformation.FunctionalSurfaceNeedsUpdate}, GeneratorUpdateRequested={baseScene.SceneInformation.GeneratorUpdateRequested}.";
        }

        private static string FormatGeneratorDiagnostics(Base3DScene baseScene)
        {
            bool updatingGenerators = GetPrivateField<bool>(baseScene, "m_UpdatingGenerators");
            return $"IsGeneratorUpToDate={baseScene.IsGeneratorUpToDate}, UpdatingGenerators={updatingGenerators}, GeneratorNeedsUpdate={baseScene.SceneInformation.GeneratorNeedsUpdate}, " + $"GeneratorUpdateRequested={baseScene.SceneInformation.GeneratorUpdateRequested}, FunctionalCutTexturesNeedUpdate={baseScene.SceneInformation.FunctionalCutTexturesNeedUpdate}, " + $"FunctionalSurfaceNeedsUpdate={baseScene.SceneInformation.FunctionalSurfaceNeedsUpdate}, SitesNeedUpdate={baseScene.SceneInformation.SitesNeedUpdate}.";
        }

        private static void WriteEmptyMRI(string path)
        {
            // Valid MRI with no extractable tissue: tests preview failure, not file loading failure.
            byte[] bytes = File.ReadAllBytes(NativeFixturePath("Nifti", "mri_t1.nii"));
            int offset = (int)BitConverter.ToSingle(bytes, 108);
            Array.Clear(bytes, offset, bytes.Length - offset);
            File.WriteAllBytes(path, bytes);
        }

        private static string NativeFixturePath(params string[] parts)
        {
            string path = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Assets", "Tests", "Fixtures", "Native");
            foreach (string part in parts)
            {
                path = Path.Combine(path, part);
            }

            return path;
        }

        private static void RequireHbpCore()
        {
            if (!HbpCoreRuntime.TryGetVersion(out _, out string error))
            {
                Assert.Ignore($"hbp_core is not installed: {error}");
            }
        }

        private static async Task CleanSceneOwnedAnatomy(Base3DScene baseScene)
        {
            if (baseScene == null) return;
            await baseScene.CleanAsync();
        }

        private static Module3DMain GetModule3DMainInstance()
        {
            FieldInfo field = typeof(Singleton<Module3DMain>).GetField("m_Instance", BindingFlags.NonPublic | BindingFlags.Static);
            return (Module3DMain)field.GetValue(null);
        }

        private static void SetModule3DMainInstance(Module3DMain module)
        {
            FieldInfo field = typeof(Singleton<Module3DMain>).GetField("m_Instance", BindingFlags.NonPublic | BindingFlags.Static);
            field.SetValue(null, module);
        }

        private sealed class SyntheticMNIScope : IDisposable
        {
            private readonly MNIObjects m_PreviousMNI;

            public SyntheticMNIScope(PlayModeTempDirectoryScope temp)
            {
                m_PreviousMNI = Object3DManager.MNI;
                Object3DManager.MNI = CreateSyntheticMNI(temp.GetPath("synthetic-mni.obj"));
            }

            public void Dispose()
            {
                Object3DManager.MNI.Clean();
                Object3DManager.MNI = m_PreviousMNI;
            }

            private static MNIObjects CreateSyntheticMNI(string objPath)
            {
                HBP.Core.DLL.Volume volume = new();
                Vector3 center = Vector3.zero;
                Assert.That(volume.LoadNIFTIFile(NativeFixturePath("Nifti", "fmri_3d.nii")), Is.True);
                using HBP.Core.DLL.BBox bbox = volume.BoundingBox;
                center = bbox.Center;

                const float halfSize = 100.0f;
                File.WriteAllLines(objPath, new[]
                {
                    VertexLine(center + new Vector3(-halfSize, -halfSize, -halfSize)),
                    VertexLine(center + new Vector3(halfSize, -halfSize, -halfSize)),
                    VertexLine(center + new Vector3(halfSize, halfSize, -halfSize)),
                    VertexLine(center + new Vector3(-halfSize, halfSize, -halfSize)),
                    VertexLine(center + new Vector3(-halfSize, -halfSize, halfSize)),
                    VertexLine(center + new Vector3(halfSize, -halfSize, halfSize)),
                    VertexLine(center + new Vector3(halfSize, halfSize, halfSize)),
                    VertexLine(center + new Vector3(-halfSize, halfSize, halfSize)),
                    "f 1 2 3",
                    "f 1 3 4",
                    "f 5 8 7",
                    "f 5 7 6",
                    "f 1 5 6",
                    "f 1 6 2",
                    "f 2 6 7",
                    "f 2 7 3",
                    "f 3 7 8",
                    "f 3 8 4",
                    "f 4 8 5",
                    "f 4 5 1"
                });

                HBP.Core.DLL.Surface left = LoadSurface(objPath);
                HBP.Core.DLL.Surface right = LoadSurface(objPath);
                HBP.Core.DLL.Surface both = (HBP.Core.DLL.Surface)left.Clone();

                MNIObjects mni = new();
                SetAutoProperty(mni, "GreyMatter", new LeftRightMesh3D("MNI Grey matter", left, right, both, MeshType.MNI));
                SetAutoProperty(mni, "WhiteMatter", new LeftRightMesh3D("MNI White matter", (HBP.Core.DLL.Surface)left.Clone(), (HBP.Core.DLL.Surface)right.Clone(), (HBP.Core.DLL.Surface)both.Clone(), MeshType.MNI));
                SetAutoProperty(mni, "MRI", new MRI3D("MNI", volume));
                SetAutoProperty(mni, "IsLoaded", true);
                return mni;
            }

            private static string VertexLine(Vector3 point)
            {
                return string.Format(CultureInfo.InvariantCulture, "v {0} {1} {2}", point.x, point.y, point.z);
            }

            private static HBP.Core.DLL.Surface LoadSurface(string objPath)
            {
                HBP.Core.DLL.Surface surface = new();
                Assert.That(surface.LoadOBJFile(objPath), Is.True, objPath);
                surface.ComputeNormals();
                return surface;
            }
        }
    }
}
