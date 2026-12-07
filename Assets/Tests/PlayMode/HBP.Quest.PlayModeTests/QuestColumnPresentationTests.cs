#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using HBP.Core.Data;
using HBP.Core.Enums;
using HBP.Core.Tools;
using HBP.Data.Module3D;
using HBP.Quest;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace HBP.Tests.Quest
{
    public sealed class QuestColumnPresentationTests
    {
        [Test]
        public void DenseSitesMatchIndividualColorsThroughFourLayersAndSortedFarFragments()
        {
            using var f = new Fixture();
            var owner = f.Columns[0];
            var column = owner.Column;
            var sites = new List<HBP.Core.Object3D.Site>();
            var materials = new List<Material>();
            var cameraObject = new GameObject("Site composition camera", typeof(Camera));
            var camera = cameraObject.GetComponent<Camera>();
            var target = new RenderTexture(128, 128, 24);
            var pixels = new Texture2D(128, 128, TextureFormat.RGBA32, false);
            var previousPipeline = QualitySettings.renderPipeline;
            var previousTarget = RenderTexture.active;
            try
            {
                QualitySettings.renderPipeline = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.RenderPipelineAsset>("Assets/Settings/Rendering/HBP-Quest-URP.asset");
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.cullingMask = 1 << 31;
                camera.targetTexture = target;
                float unit = column.transform.lossyScale.x;
                camera.nearClipPlane = unit;
                camera.farClipPlane = 100 * unit;
                camera.transform.SetPositionAndRotation(column.transform.TransformPoint(Vector3.back * 12), column.transform.rotation);
                for (int i = 0; i < 256; i++)
                {
                    var item = new GameObject("Site", typeof(MeshFilter), typeof(MeshRenderer), typeof(SphereCollider), typeof(HBP.Core.Object3D.Site)) { layer = 31 };
                    item.transform.SetParent(column.transform, false);
                    item.GetComponent<MeshFilter>().sharedMesh = HBP.Core.Object3D.SharedMeshes.Site;
                    var site = item.GetComponent<HBP.Core.Object3D.Site>();
                    sites.Add(site);
                    item.transform.localPosition = Vector3.forward * (2.2f * i);
                    if (i >= 7)
                    {
                        site.IsActive = false;
                        continue;
                    }

                    var material = new Material(Shader.Find("HBP/Site"));
                    material.color = new Color(.15f + i * .12f, .8f - i * .1f, i % 2, .22f);
                    materials.Add(material);
                    site.DisplayMaterial = material;
                }

                // A separate ordinary transparent renderer must sort between two far sites.
                var other = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                other.layer = 31;
                other.transform.SetParent(column.transform, false);
                other.transform.localPosition = Vector3.forward * 10;
                other.GetComponent<MeshRenderer>().sharedMaterial = materials[0];
                Color32 reference = CenterPixel();
                Assert.That(reference.g, Is.GreaterThan(25));
                typeof(Column3D).GetProperty("Sites").SetValue(column, sites);
                f.View.CompletePlacement(f.Presentation);
                void BeforeCamera(UnityEngine.Rendering.ScriptableRenderContext context, Camera renderingCamera) => typeof(QuestAnatomyView).GetMethod("BeforePipelineCamera", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(f.View, new object[] { context, renderingCamera });
                Color32 actual;
                UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering += BeforeCamera;
                try
                {
                    actual = CenterPixel();
                }
                finally
                {
                    UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering -= BeforeCamera;
                }

                Assert.That(sites[0].GetComponent<MeshRenderer>().sharedMaterial.shader.name, Is.EqualTo("HBP/Quest/Site Far"));
                Assert.That((int)actual.r, Is.EqualTo((int)reference.r).Within(2), $"expected {reference}, rendered {actual}");
                Assert.That((int)actual.g, Is.EqualTo((int)reference.g).Within(2));
                Assert.That((int)actual.b, Is.EqualTo((int)reference.b).Within(2));
                Assert.That(sites[0].DisplayMaterial, Is.SameAs(materials[0]));
                Assert.That(sites[0].GetComponent<SphereCollider>().enabled, Is.True);

                Color32 CenterPixel()
                {
                    camera.Render();
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    pixels.Apply();
                    return pixels.GetPixel(64, 64);
                }
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previousTarget;
                QualitySettings.renderPipeline = previousPipeline;
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(pixels);
                foreach (var material in materials) Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void EdgesFollowPresentedVisualizationsAcrossSelectionChanges()
        {
            using var first = new Fixture();
            using var second = new Fixture();
            var headset = new GameObject("Contours headset", typeof(Camera)) { tag = "MainCamera" };
            try
            {
                var camera = headset.GetComponent<Camera>();
                var settingsType = AssetDatabase.LoadAssetAtPath<MonoScript>("Assets/Scripts/HBP/Rendering/HBPEdgeCameraSettings.cs").GetClass();
                var settings = headset.AddComponent(settingsType);
                var edgesEnabled = settingsType.GetProperty("EdgesEnabled");
                var beforeCamera = typeof(QuestAnatomyView).GetMethod("BeforeCamera", BindingFlags.NonPublic | BindingFlags.Instance);
                first.View.CompletePlacement(first.Presentation);
                QuestSceneTestBinding.Attach(first.View, second.Scene, QuestColumnDisplayMode.Split).AddRange(second.Columns);
                first.View.CompletePlacement(first.View.Find(second.Scene));
                second.Scene.EdgeMode = true;
                first.View.SelectContext(second.Scene, second.Columns[0].Column);
                beforeCamera.Invoke(first.View, new object[] { camera });

                var cut = new GameObject("New cut", typeof(MeshRenderer));
                cut.transform.SetParent(second.Columns[1].ScientificFrame, false);
                second.Columns[1].Column.BrainCutMeshes.Add(cut);
                first.View.SelectContext(first.Scene, first.Columns[0].Column);
                beforeCamera.Invoke(first.View, new object[] { camera });

                uint edgeLayer = RenderingLayerMask.GetMask("Quest Edges");
                Assert.That(edgesEnabled.GetValue(settings), Is.True, "an unselected visualization still needs the contour passes");
                Assert.That(first.Columns[0].Column.BrainMesh.GetComponent<Renderer>().renderingLayerMask & edgeLayer, Is.Zero);
                foreach (var column in second.Columns)
                    Assert.That(column.Column.BrainMesh.GetComponent<Renderer>().renderingLayerMask & edgeLayer, Is.EqualTo(edgeLayer));
                Assert.That(cut.GetComponent<Renderer>().renderingLayerMask & edgeLayer, Is.EqualTo(edgeLayer));

                second.Scene.EdgeMode = false;
                beforeCamera.Invoke(first.View, new object[] { camera });
                Assert.That(edgesEnabled.GetValue(settings), Is.False);
                Assert.That(cut.GetComponent<Renderer>().renderingLayerMask & edgeLayer, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(headset);
            }
        }

        [Test]
        public void SingleFollowsSelectedColumnAndKeepsPoseWithoutRepeatingSelection()
        {
            using var f = new Fixture();
            f.Select(1);
            f.View.CompletePlacement(f.Presentation);
            f.Columns[1].transform.SetPositionAndRotation(new Vector3(1, 2, 3), Quaternion.Euler(15, 25, 35));
            f.Columns[1].transform.localScale = Vector3.one * 1.7f;
            f.Tick();
            Assert.That(f.View.IsColumnPresented(f.Columns[1]), Is.True);
            Assert.That(f.View.CanInteractWithColumn(f.Columns[0]), Is.False);
            Assert.That(f.Columns[0].Column.BrainMesh.GetComponent<Renderer>().forceRenderingOff, Is.True);
            Assert.That(f.Columns.All(column => column.gameObject.activeSelf), Is.True);
            int selections = 0;
            f.Columns[0].Column.OnSelect.AddListener(() => selections++);
            f.Select(0); // Same path used by a direct canonical selection mutation.
            f.Tick();
            f.Tick();
            Assert.That(f.Columns[0].transform.position, Is.EqualTo(new Vector3(1, 2, 3)));
            Assert.That(f.Columns[0].transform.localScale.x, Is.EqualTo(1.7f));
            f.View.SelectContext(f.Scene, f.Columns[0].Column);
            Assert.That(selections, Is.EqualTo(1));
        }

        [Test]
        public void SplitMergeUsesFrozenTargetAndRegularSubsequentSplit()
        {
            using var f = new Fixture();
            var headset = new GameObject("Merge headset", typeof(Camera));
            headset.tag = "MainCamera";
            try
            {
                headset.transform.SetPositionAndRotation(new Vector3(3, 1, 2), Quaternion.Euler(-15, 40, 12));
                f.Select(0);
                f.View.CompletePlacement(f.Presentation);
                Assert.That(f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Split), Is.True);
                Assert.That(f.Columns.All(column => !f.View.CanInteractWithColumn(column)), Is.True);
                Assert.That(f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Single), Is.False);
                f.Advance(1);
                Assert.That(f.Columns.All(column => f.View.CanInteractWithColumn(column)), Is.True);
                var rotation = Quaternion.Euler(30, 40, 50);
                f.Columns[1].transform.SetPositionAndRotation(new Vector3(2, 3, 4), rotation);
                f.Columns[1].transform.localScale = Vector3.one * 2;
                f.Select(1);
                Vector3 center = headset.transform.position + headset.transform.forward * QuestSceneLayout.Distance;
                Vector3 origin = f.Columns[1].transform.position + center - f.Columns[1].Manipulator.GrabCenter;
                Assert.That(f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Single), Is.True);
                f.Advance(.4f);
                headset.transform.position += Vector3.right * 2;
                f.Select(0);
                f.Advance(.6f);
                f.Tick();
                Assert.That(Vector3.Distance(f.Columns[0].Manipulator.GrabCenter, center), Is.LessThan(.0001f));
                Assert.That(f.Columns[0].transform.localScale.x, Is.EqualTo(2));
                Assert.That(Quaternion.Angle(f.Columns[0].transform.rotation, rotation), Is.LessThan(.001f));
                Assert.That(f.View.IsColumnPresented(f.Columns[1]), Is.False);
                Assert.That(f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Split), Is.True);
                f.Advance(1);
                Assert.That(Vector3.Distance((f.Columns[0].transform.position + f.Columns[1].transform.position) * .5f, origin), Is.LessThan(.0001f));
            }
            finally
            {
                Object.DestroyImmediate(headset);
            }
        }

        [Test]
        public void RepeatedSplitMergeCentersTheAnatomyWithoutAccumulatingDrift()
        {
            using var f = new Fixture();
            var headset = new GameObject("Stable merge headset", typeof(Camera));
            headset.tag = "MainCamera";
            try
            {
                headset.transform.SetPositionAndRotation(new Vector3(-2, 1.6f, 4), Quaternion.Euler(20, 70, -10));
                Vector3 center = headset.transform.position + headset.transform.forward * QuestSceneLayout.Distance;
                f.View.CompletePlacement(f.Presentation);
                for (int cycle = 0; cycle < 6; cycle++)
                {
                    Assert.That(f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Split), Is.True);
                    f.Advance(1);
                    int selected = cycle % f.Columns.Length;
                    f.Select(selected);
                    f.Columns[selected].transform.position += new Vector3(cycle, .3f, -.2f);
                    Assert.That(f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Single), Is.True);
                    f.Advance(1);
                    foreach (var column in f.Columns)
                        Assert.That(Vector3.Distance(column.Manipulator.GrabCenter, center), Is.LessThan(.0001f));
                }
            }
            finally
            {
                Object.DestroyImmediate(headset);
            }
        }

        [Test]
        public void HideFinishesTransitionAndReleasesInteractions()
        {
            using var f = new Fixture();
            f.View.CompletePlacement(f.Presentation);
            int changes = 0;
            f.View.OnPresentationChanging.AddListener(_ => changes++);
            f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Split);
            f.Scene.UpdateVisibleState(false, false);
            typeof(QuestAnatomyView).GetMethod("ApplyVisibility", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(f.View, new object[] { f.Presentation, false });
            Assert.That(f.Presentation.IsTransitioning, Is.False);
            Assert.That(f.Columns.All(column => !f.View.IsColumnPresented(column)), Is.True);
            Assert.That(changes, Is.GreaterThanOrEqualTo(2));
            Assert.That(f.Columns.All(column => column.gameObject.activeSelf), Is.True);
        }

        [Test]
        public async Task HiddenDynamicColumnKeepsAdvancingItsTimeline()
        {
            using var f = new Fixture(dynamicFirst: true);
            f.Select(1);
            f.View.CompletePlacement(f.Presentation);
            f.Tick();
            var timeline = ((Column3DIEEG)f.Columns[0].Column).Timeline;
            timeline.Step = 100;
            timeline.IsPlaying = true;
            await UniTask.Delay(TimeSpan.FromMilliseconds(80));
            await UniTask.NextFrame(PlayerLoopTiming.LastPostLateUpdate);
            Assert.That(f.View.IsColumnPresented(f.Columns[0]), Is.False);
            Assert.That(timeline.CurrentIndex, Is.GreaterThan(0), $"active={f.Columns[0].Column.gameObject.activeInHierarchy}, enabled={f.Columns[0].Column.enabled}, playing={timeline.IsPlaying}, length={timeline.Length}, step={timeline.Step}, dt={Time.deltaTime}");
        }

        [Test]
        public void TitlesUseBoundsWorldUpAndHeadPositionUnderRotationAndScale()
        {
            using var f = new Fixture();
            var column = f.Columns[0];
            column.transform.SetPositionAndRotation(new Vector3(1, 2, 3), Quaternion.Euler(40, 60, 20));
            column.transform.localScale = Vector3.one * 2;
            var head = new Vector3(0, 1, 0);
            column.RefreshTitle(head);
            var title = (Component)new SerializedObject(column).FindProperty("label").objectReferenceValue;
            var frame = column.Column.BrainMesh.transform;
            var expected = frame.TransformPoint(f.Mesh.bounds.center) + Vector3.up * (.5f * 100 + 10) * .002f;
            Assert.That(Vector3.Distance(title.transform.position, expected), Is.LessThan(.0001f));
            Assert.That(Vector3.Dot(title.transform.forward, (title.transform.position - head).normalized), Is.GreaterThan(.999f));
        }

        [Test]
        public void ReplacementRetainsModeAndPosesAndPlacesNewColumns()
        {
            using var previous = new Fixture();
            using var next = new Fixture();
            previous.View.CompletePlacement(previous.Presentation);
            previous.Columns[0].transform.position = new Vector3(1, 2, 3);
            next.Restore(previous.Presentation);
            Assert.That(next.Columns.All(column => column.transform.position == new Vector3(1, 2, 3)), Is.True);
            previous.View.SetColumnDisplayMode(previous.Scene, QuestColumnDisplayMode.Split);
            previous.Advance(1);
            previous.Columns[0].transform.position = new Vector3(4, 5, 6);
            typeof(Column3D).GetProperty("ColumnData").SetValue(next.Columns[1].Column, new AnatomicColumn("New", new BaseConfiguration(), new AnatomicConfiguration(), "new-column"));
            next.Restore(previous.Presentation);
            Assert.That(next.Presentation.DisplayMode, Is.EqualTo(QuestColumnDisplayMode.Split));
            Assert.That(next.Columns[0].transform.position, Is.EqualTo(new Vector3(4, 5, 6)));
            Assert.That(next.Columns[1].transform.position, Is.Not.EqualTo(Vector3.zero));
            Assert.That(next.Columns[0].WorldLayoutBounds().Intersects(next.Columns[1].WorldLayoutBounds()), Is.False);
        }

        [Test]
        public void TimelineVisibilityIsPerVisualizationAndRequiresProjectedNavigableActivity()
        {
            using var first = new Fixture(dynamicFirst: true);
            using var second = new Fixture(dynamicFirst: true);
            var headset = new GameObject("Timeline headset", typeof(Camera));
            headset.tag = "MainCamera";
            try
            {
                first.View.CompletePlacement(first.Presentation);
                second.View.CompletePlacement(second.Presentation);
                var firstTimeline = first.TimelineView(0);
                var secondTimeline = second.TimelineView(0);
                first.SetProjection(ActivityProjectionState.Computing);
                first.RefreshTimeline(0, headset.GetComponent<Camera>());
                Assert.That(firstTimeline.gameObject.activeSelf, Is.False);

                first.SetProjection(ActivityProjectionState.Ready);
                second.SetProjection(ActivityProjectionState.Ready);
                first.RefreshTimeline(0, headset.GetComponent<Camera>());
                second.RefreshTimeline(0, headset.GetComponent<Camera>());
                Assert.That(firstTimeline.gameObject.activeSelf && secondTimeline.gameObject.activeSelf, Is.True);
                Assert.That(firstTimeline.transform.position.y, Is.LessThan(first.Columns[0].Manipulator.GrabCenter.y));
                first.Scene.InvalidateActivityField(clearRenderedActivity: false);
                Assert.That(first.Scene.ProjectionState, Is.EqualTo(ActivityProjectionState.Stale));
                first.RefreshTimeline(0, headset.GetComponent<Camera>());
                Assert.That(firstTimeline.gameObject.activeSelf, Is.True, "The retained projection remains navigable.");
                first.View.SetTimelineVisibility(first.Scene, false);
                Assert.That(firstTimeline.gameObject.activeSelf, Is.False);
                Assert.That(secondTimeline.gameObject.activeSelf, Is.True);
                second.Restore(first.Presentation);
                Assert.That(second.Presentation.ShowTimeline, Is.False);
                second.View.SetTimelineVisibility(second.Scene, true);
                second.SetProjection(ActivityProjectionState.Absent);
                second.RefreshTimeline(0, headset.GetComponent<Camera>());
                Assert.That(secondTimeline.gameObject.activeSelf, Is.False);
                second.SetProjection(ActivityProjectionState.Ready);
                typeof(BasicTimeline).GetProperty("Length").SetValue(second.Columns[0].Column.NavigationTimeline, 1);
                second.RefreshTimeline(0, headset.GetComponent<Camera>());
                Assert.That(secondTimeline.gameObject.activeSelf, Is.False, "A series with one sample has no navigation.");

                first.View.SetTimelineVisibility(first.Scene, true);
                first.View.SetColumnDisplayMode(first.Scene, QuestColumnDisplayMode.Split);
                first.Advance(1);
                first.RefreshTimeline(1, headset.GetComponent<Camera>());
                Assert.That(first.TimelineView(1).gameObject.activeSelf, Is.False, "An anatomical column has no navigation timeline.");
            }
            finally
            {
                Object.DestroyImmediate(headset);
            }
        }

        [Test]
        public void TimelineControlsSeekLinkAndAlignWhenReturningToSingle()
        {
            using var f = new Fixture(dynamicFirst: true, dynamicSecond: true);
            var headset = new GameObject("Timeline headset", typeof(Camera));
            try
            {
                var camera = headset.GetComponent<Camera>();
                f.View.CompletePlacement(f.Presentation);
                f.SetProjection(ActivityProjectionState.Ready);
                f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Split);
                f.Advance(1);
                f.RefreshTimeline(0, camera);
                f.RefreshTimeline(1, camera);
                var timeline = f.TimelineView(0);
                var fields = new SerializedObject(timeline);
                var play = (Toggle)fields.FindProperty("play").objectReferenceValue;
                var loop = (Toggle)fields.FindProperty("loop").objectReferenceValue;
                var link = (Toggle)fields.FindProperty("link").objectReferenceValue;
                var step = (QuestTextInputField)fields.FindProperty("step").objectReferenceValue;
                var plus = (Button)fields.FindProperty("plus").objectReferenceValue;
                var track = (QuestTimelineTrack)fields.FindProperty("track").objectReferenceValue;
                var segment = ((RectTransform)fields.FindProperty("segments").objectReferenceValue).GetChild(0);
                var markers = segment.GetComponentsInChildren<QuestTimelineMarker>();
                Assert.That(markers.Select(marker => marker.name), Is.EquivalentTo(new[] { "Main Event(Clone)", "Secondary Event(Clone)" }));
                var main = markers.Single(marker => marker.name.StartsWith("Main", StringComparison.Ordinal));
                var secondary = markers.Single(marker => marker.name.StartsWith("Secondary", StringComparison.Ordinal));
                Assert.That(((RectTransform)secondary.transform).anchorMin.x, Is.EqualTo(.5f).Within(.01f));
                var tooltip = (Text)fields.FindProperty("eventTooltip").objectReferenceValue;
                var hover = new QuestPointerEventData(null) { pointerId = -10 };
                main.OnPointerEnter(hover);
                Assert.That(tooltip.text, Is.EqualTo("event | 0 ms"));
                secondary.OnPointerEnter(hover);
                Assert.That(tooltip.text, Is.EqualTo("response | 1500 ms | 75%"));
                secondary.OnPointerExit(hover);
                var source = f.Columns[0].Column.NavigationTimeline;
                var other = f.Columns[1].Column.NavigationTimeline;
                f.Scene.InvalidateActivityField(clearRenderedActivity: false);
                step.onEndEdit.Invoke("3");
                plus.onClick.Invoke();
                loop.isOn = true;
                play.isOn = true;
                Assert.That(source.CurrentIndex, Is.EqualTo(3));
                Assert.That(other.CurrentIndex, Is.Zero);

                link.isOn = true;
                Assert.That(f.Presentation.GlobalTimeline, Is.True);
                Assert.That(other.CurrentIndex, Is.EqualTo(3));
                Assert.That(other.IsPlaying && other.IsLooping, Is.True);
                Assert.That(other.Step, Is.EqualTo(3));
                f.RefreshTimeline(0, camera);
                var activated = AssetDatabase.LoadAssetAtPath<HBP.Theme.ColorBlock>("Assets/Resources/Themes/Quest/Settings/Toolbar Activated Colors.asset");
                Assert.That(link.colors.normalColor, Is.EqualTo(activated.NormalColor));
                Assert.That(play.colors.normalColor, Is.EqualTo(activated.NormalColor));
                Assert.That(loop.colors.normalColor, Is.EqualTo(activated.NormalColor));
                Canvas.ForceUpdateCanvases();
                var rail = (RectTransform)track.handleRect.parent;
                var pointer = new QuestPointerEventData(null) { pointerId = -10 };
                pointer.Ray = new Ray(rail.TransformPoint(new Vector3(rail.rect.center.x, 0, 0)) - rail.forward, rail.forward);
                track.OnPointerDown(pointer);
                Assert.That(source.CurrentIndex, Is.EqualTo(Mathf.RoundToInt((source.Length - 1) * .5f)));
                Assert.That(other.CurrentIndex, Is.EqualTo(source.CurrentIndex));

                f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Single);
                pointer.Ray = new Ray(rail.TransformPoint(new Vector3(rail.rect.xMax + 20, 0, 0)) - rail.forward, rail.forward);
                track.OnDrag(pointer);
                Assert.That(source.CurrentIndex, Is.LessThan(source.Length - 1));
                f.Advance(1);
                f.RefreshTimeline(0, camera);
                f.RefreshTimeline(1, camera);
                Assert.That(link.gameObject.activeSelf || f.TimelineView(1).gameObject.activeSelf, Is.False);
                f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Split);
                Assert.That(f.Presentation.GlobalTimeline, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(headset);
            }
        }

        [Test]
        public async Task SplitFinishesWithTimeScaleZero()
        {
            using var f = new Fixture();
            float previous = Time.timeScale;
            try
            {
                Time.timeScale = 0;
                f.View.CompletePlacement(f.Presentation);
                f.View.SetColumnDisplayMode(f.Scene, QuestColumnDisplayMode.Split);
                float started = Time.unscaledTime;
                do
                {
                    await UniTask.NextFrame();
                    f.Tick();
                } while (Time.unscaledTime - started < 1.1f);

                Assert.That(f.Presentation.IsTransitioning, Is.False);
            }
            finally
            {
                Time.timeScale = previous;
            }
        }

        [Test]
        public void DisplayControlsSelectColumnsAndLockDuringTransitions()
        {
            using var f = new Fixture();
            f.View.CompletePlacement(f.Presentation);
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Quest/UI/Quest Display Window.prefab"));
            try
            {
                root.GetComponent<QuestWindowFollower>().enabled = false;
                root.GetComponent<QuestWindow>().Open();
                var panel = root.GetComponent<QuestDisplayPanel>();
                QuestWindowInteractionTests.Set(panel, "view", f.View);

                void Refresh()
                {
                    typeof(QuestDisplayPanel).GetMethod("Refresh", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(panel, null);
                    foreach (var row in root.GetComponentsInChildren<QuestSceneRow>(true)) RefreshRow(row);
                }

                Refresh();
                var fields = new SerializedObject(root.GetComponentInChildren<QuestSceneRow>(true));
                var selector = (QuestDropdown)fields.FindProperty("columnSelector").objectReferenceValue;
                var separate = (Toggle)fields.FindProperty("separateColumns").objectReferenceValue;
                Assert.That(selector.interactable, Is.True);
                selector.value = 1;
                Assert.That(f.Scene.SelectedColumn, Is.SameAs(f.Columns[1].Column));
                separate.isOn = true;
                Refresh();
                Assert.That(selector.gameObject.activeSelf, Is.True);
                Assert.That(selector.interactable, Is.False);
                Assert.That(separate.interactable, Is.False);
                f.Advance(1);
                Refresh();
                Assert.That(separate.interactable, Is.True);
                Assert.That(selector.interactable, Is.True);
                var poses = f.Columns.Select(column => column.transform.position).ToArray();
                selector.value = 0;
                Assert.That(f.Scene.SelectedColumn, Is.SameAs(f.Columns[0].Column));
                Assert.That(f.Columns.All(column => f.View.IsColumnPresented(column)), Is.True);
                Assert.That(f.Columns.Select(column => column.transform.position), Is.EqualTo(poses));
                separate.isOn = false;
                f.Advance(1);
                Refresh();
                Assert.That(selector.value, Is.EqualTo(0));
                foreach (var column in f.Columns) column.Column.IsSelected = false;
                Refresh();
                Assert.That(selector.options[0].text, Is.EqualTo("Select a column"));
                selector.value = 1;
                Assert.That(f.Scene.SelectedColumn, Is.SameAs(f.Columns[0].Column));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void EachRowTargetsItsOwnVisualizationAndLocksOnlyItsTransition()
        {
            using var first = new Fixture();
            using var second = new Fixture();
            first.View.CompletePlacement(first.Presentation);
            QuestSceneTestBinding.Attach(first.View, second.Scene).AddRange(second.Columns);
            var secondPresentation = first.View.Find(second.Scene);
            first.View.CompletePlacement(secondPresentation);
            first.View.SelectContext(first.Scene, first.Columns[0].Column);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Quest/UI/Quest Scene Row.prefab");
            var firstRow = Object.Instantiate(prefab).GetComponent<QuestSceneRow>();
            var secondRow = Object.Instantiate(prefab).GetComponent<QuestSceneRow>();
            try
            {
                firstRow.Bind(first.Presentation, null, first.View);
                secondRow.Bind(secondPresentation, null, first.View);
                var firstFields = new SerializedObject(firstRow);
                var secondFields = new SerializedObject(secondRow);
                var firstSelector = (QuestDropdown)firstFields.FindProperty("columnSelector").objectReferenceValue;
                var secondSelector = (QuestDropdown)secondFields.FindProperty("columnSelector").objectReferenceValue;
                var secondSplit = (Toggle)secondFields.FindProperty("separateColumns").objectReferenceValue;
                secondSplit.isOn = true;
                RefreshRow(firstRow);
                RefreshRow(secondRow);
                Assert.That(first.View.Scene, Is.SameAs(first.Scene), "Splitting another row does not require selecting it.");
                Assert.That(first.Presentation.DisplayMode, Is.EqualTo(QuestColumnDisplayMode.Single));
                Assert.That(secondPresentation.DisplayMode, Is.EqualTo(QuestColumnDisplayMode.Split));
                Assert.That(firstSelector.interactable, Is.True);
                Assert.That(secondSelector.interactable, Is.False);
                typeof(QuestAnatomyView).GetMethod("AdvanceTransition", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { secondPresentation, 1f });
                RefreshRow(secondRow);
                secondSelector.value = 1;
                Assert.That(second.Scene.SelectedColumn, Is.SameAs(second.Columns[1].Column));
                Assert.That(first.Scene.SelectedColumn, Is.SameAs(first.Columns[0].Column));
                Assert.That(second.Columns.All(column => first.View.IsColumnPresented(column)), Is.True);
                second.Select(0); // Incoming selection is reflected without a control callback.
                RefreshRow(secondRow);
                Assert.That(secondSelector.value, Is.EqualTo(0));
                second.Scene.UpdateVisibleState(false, false);
                RefreshRow(secondRow);
                Assert.That(secondSelector.interactable, Is.False);
                Assert.That(secondSplit.interactable, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(firstRow.gameObject);
                Object.DestroyImmediate(secondRow.gameObject);
            }
        }

        private static void RefreshRow(QuestSceneRow row) => typeof(QuestSceneRow).GetMethod("Refresh", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(row, null);

        [Test]
        public async Task TriangleErasingSuspendsActivityAndClosesPopupsAcrossContexts()
        {
            using var first = new Fixture(dynamicFirst: true);
            using var second = new Fixture();
            using var surface = new HBP.Core.DLL.Surface();
            using var grid = new HBP.Core.DLL.ActivityProjectionGrid();
            using var generator = new HBP.Core.DLL.IEEGGenerator();
            using var density = new HBP.Core.DLL.DensityGenerator();
            typeof(HBP.Core.DLL.ActivityGenerator).GetProperty("ProjectionGrid").SetValue(generator, grid);
            typeof(HBP.Core.DLL.ActivityGenerator).GetProperty("ProjectionGrid").SetValue(density, grid);
            typeof(Column3D).GetProperty("ActivityGenerator").SetValue(first.Columns[0].Column, generator);
            typeof(Column3D).GetProperty("ActivityGenerator").SetValue(first.Columns[1].Column, density);
            first.SetProjection(ActivityProjectionState.Ready);
            var firstEraser = PrepareEraser(first.Scene);
            var secondEraser = PrepareEraser(second.Scene);
            secondEraser.Mode = TriangleSelectionMode.Atlas;
            QuestSceneTestBinding.Attach(first.View, second.Scene).AddRange(second.Columns);
            first.View.SelectContext(first.Scene, first.Columns[0].Column);

            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Quest/UI/Quest Triangle Erasing Window.prefab"));
            try
            {
                root.GetComponent<QuestWindowFollower>().enabled = false;
                var panel = root.GetComponent<QuestTriangleErasingPanel>();
                QuestWindowInteractionTests.Set(panel, "view", first.View);
                root.GetComponent<QuestWindow>().Open();
                var fields = new SerializedObject(panel);
                var mode = (QuestDropdown)fields.FindProperty("mode").objectReferenceValue;
                var atlas = (QuestDropdown)fields.FindProperty("atlas").objectReferenceValue;
                var activity = (QuestTextInputField)fields.FindProperty("activity").objectReferenceValue;
                var refresh = typeof(QuestTriangleErasingPanel).GetMethod("Refresh", BindingFlags.NonPublic | BindingFlags.Instance);
                await UniTask.NextFrame();

                mode.value = 3;
                Assert.That(firstEraser.Mode, Is.EqualTo(TriangleSelectionMode.Activity));
                Assert.That(panel.CapturesGrip, Is.True);
                first.Scene.InvalidateActivityField(clearRenderedActivity: false);
                mode.Show();
                await UniTask.NextFrame();
                var popup = mode.transform.Find("Dropdown List");
                Assert.That(popup, Is.Not.Null);
                var options = popup.GetComponentsInChildren<Toggle>();
                Assert.That(options[3].interactable, Is.True);
                Assert.That(options[4].interactable, Is.False);

                first.View.SelectContext(first.Scene, first.Columns[1].Column);
                refresh.Invoke(panel, null);
                Assert.That(popup.gameObject.activeSelf, Is.False);
                Assert.That(firstEraser.Mode, Is.EqualTo(TriangleSelectionMode.Activity));
                Assert.That(activity.interactable, Is.False);
                Assert.That(panel.CapturesGrip, Is.False);

                Assert.That(first.View.SetColumnDisplayMode(first.Scene, QuestColumnDisplayMode.Split), Is.True);
                first.Advance(1);
                refresh.Invoke(panel, null);
                Assert.That(panel.CapturesGrip, Is.True, "Split can still target the visible functional column.");
                Assert.That(first.View.SetColumnDisplayMode(first.Scene, QuestColumnDisplayMode.Single), Is.True);
                first.Advance(1);
                refresh.Invoke(panel, null);
                Assert.That(panel.CapturesGrip, Is.False);

                mode.Show();
                await UniTask.NextFrame();
                popup = mode.transform.Find("Dropdown List");
                Assert.That(popup.GetComponentsInChildren<Toggle>()[3].interactable, Is.False);
                first.View.SelectContext(second.Scene, second.Columns[0].Column);
                mode.onValueChanged.Invoke(0);
                Assert.That(secondEraser.Mode, Is.EqualTo(TriangleSelectionMode.Atlas));
                refresh.Invoke(panel, null);
                Assert.That(popup.gameObject.activeSelf, Is.False);
                Assert.That(mode.value, Is.EqualTo(4));
                Assert.That(atlas.captionText.text, Is.EqualTo("Not available"));
                Assert.That(atlas.interactable, Is.False);
                Assert.That(firstEraser.IsEnabled, Is.False);

                first.View.SelectContext(first.Scene, first.Columns[0].Column);
                refresh.Invoke(panel, null);
                Assert.That(mode.value, Is.EqualTo(3));
                Assert.That(activity.interactable, Is.True);
                Assert.That(panel.CapturesGrip, Is.True);
                Assert.That(firstEraser.VisibilityMask, Is.All.EqualTo(1));
                Assert.That(secondEraser.VisibilityMask, Is.All.EqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(root);
                typeof(Column3D).GetProperty("ActivityGenerator").SetValue(first.Columns[0].Column, null);
                typeof(Column3D).GetProperty("ActivityGenerator").SetValue(first.Columns[1].Column, null);
            }

            TriangleEraser PrepareEraser(Base3DScene scene)
            {
                var meshManager = scene.gameObject.AddComponent<MeshManager>();
                typeof(MeshManager).GetProperty("BrainSurface").SetValue(meshManager, surface);
                QuestWindowInteractionTests.Set(scene, "m_MeshManager", meshManager);
                var eraser = scene.gameObject.AddComponent<TriangleEraser>();
                QuestWindowInteractionTests.Set(scene, "m_TriangleEraser", eraser);
                QuestWindowInteractionTests.Set(eraser, "m_Scene", scene);
                QuestWindowInteractionTests.Set(eraser, "m_Visibility", new[] { 1, 1 });
                return eraser;
            }
        }

        private sealed class Fixture : IDisposable
        {
            private readonly GameObject data = new("Inactive scientific fixture"), root = new("Column presentations");
            public readonly Mesh Mesh;
            public readonly QuestAnatomyView View;
            public readonly Base3DScene Scene;
            public readonly QuestAnatomyView.Presentation Presentation;
            public readonly QuestColumnPresentation[] Columns = new QuestColumnPresentation[2];

            public Fixture(bool dynamicFirst = false, bool dynamicSecond = false)
            {
                data.SetActive(false);
                View = data.AddComponent<QuestAnatomyView>();
                Scene = QuestSceneTestBinding.VisibleScene(data);
                var columns = QuestSceneTestBinding.Attach(View, Scene);
                Presentation = View.Find(Scene);
                Mesh = new Mesh { vertices = new[] { new Vector3(-20, -50, 0), new Vector3(80, -50, 0), new Vector3(80, 50, 0), new Vector3(-20, 50, 0) }, triangles = new[] { 0, 1, 2, 0, 2, 3 } };
                Mesh.RecalculateBounds();
                for (int i = 0; i < 2; i++)
                {
                    var wrapper = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Quest/3D/QuestColumn.prefab"), root.transform);
                    var presentation = wrapper.GetComponent<QuestColumnPresentation>();
                    presentation.enabled = false;
                    var source = new GameObject("Column data");
                    source.transform.SetParent(data.transform, false);
                    Column3D column;
                    Column model;
                    if (i == 0 ? dynamicFirst : dynamicSecond)
                    {
                        column = source.AddComponent<Column3DIEEG>();
                        var ev = new HBP.Core.Data.Event("event", new[] { 1 }, MainSecondaryEnum.Main);
                        var secondary = new HBP.Core.Data.Event("response", new[] { 2 }, MainSecondaryEnum.Secondary);
                        var sub = new SubBloc("sub", 0, MainSecondaryEnum.Main, new TimeWindow(0, 3000), new TimeWindow(0, 0), new[] { ev, secondary }, Array.Empty<Icon>(), Array.Empty<Treatment>());
                        var bloc = new Bloc("bloc", 0, "", "sub_event_CODE", new[] { sub });
                        var stats = new Dictionary<SubBloc, List<SubBlocEventsStatistics>>
                        {
                            [sub] = new()
                            {
                                new SubBlocEventsStatistics
                                {
                                    StatisticsByEvent = new()
                                    {
                                        [ev] = new EventStatistics { NumberOfOccurences = 1, NumberOfOccurenceBySubTrial = 1 },
                                        [secondary] = new EventStatistics { NumberOfOccurences = 1, NumberOfOccurenceBySubTrial = .75f, RoundedTimeFromStart = 1500, TimeFromStart = 1500 }
                                    }
                                }
                            }
                        };
                        var ieeg = new IEEGColumn { Name = "Dynamic", Bloc = bloc };
                        ieeg.Data.Timeline = ieeg.Data.ProjectionTimeline = new Timeline(bloc, stats, new Dictionary<SubBloc, int> { [sub] = 0 }, new Frequency(100));
                        model = ieeg;
                    }
                    else
                    {
                        column = source.AddComponent<Column3DAnatomy>();
                        model = new AnatomicColumn("Column " + i, new BaseConfiguration(), new AnatomicConfiguration(), "column-" + i);
                    }

                    typeof(Column3D).GetProperty("ColumnData").SetValue(column, model);
                    var brain = new GameObject("Brain", typeof(MeshFilter), typeof(MeshRenderer));
                    brain.transform.SetParent(source.transform, false);
                    brain.GetComponent<MeshFilter>().sharedMesh = Mesh;
                    typeof(Column3D).GetProperty("BrainMesh").SetValue(column, brain);
                    typeof(QuestColumnPresentation).GetMethod("BindTimeline", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(presentation, new object[] { View, Presentation });
                    presentation.Bind(Scene, column);
                    Scene.Columns.Add(column);
                    column.OnSelect.AddListener(() =>
                    {
                        foreach (var other in Scene.Columns)
                            if (other != column)
                                other.IsSelected = false;
                    });
                    columns.Add(presentation);
                    Columns[i] = presentation;
                }

                Select(0);
            }

            public void Select(int index)
            {
                foreach (var column in Columns) column.Column.IsSelected = false;
                Columns[index].Column.IsSelected = true;
            }

            public void Tick() => typeof(QuestAnatomyView).GetMethod("LateUpdate", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(View, null);
            public void Advance(float delta) => typeof(QuestAnatomyView).GetMethod("AdvanceTransition", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { Presentation, delta });
            public void Restore(QuestAnatomyView.Presentation previous) => typeof(QuestAnatomyView).GetMethod("RestorePresentation", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { Presentation, previous });
            public QuestTimeline TimelineView(int index) => Columns[index].GetComponentInChildren<QuestTimeline>(true);
            public void RefreshTimeline(int index, Camera camera) => typeof(QuestColumnPresentation).GetMethod("RefreshTimeline", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Columns[index], new object[] { camera });

            public void SetProjection(ActivityProjectionState state)
            {
                Scene.AllowCurrentSurfaceProjection();
                typeof(Base3DScene).GetField("m_ProjectionState", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(Scene, state);
            }

            public void Dispose()
            {
                QuestSceneTestBinding.Clear(View);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(data);
                Object.DestroyImmediate(Mesh);
            }
        }
    }
}
#endif
