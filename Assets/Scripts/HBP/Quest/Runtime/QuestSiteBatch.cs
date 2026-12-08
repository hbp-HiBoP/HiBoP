using System;
using System.Collections.Generic;
using HBP.Core.Object3D;
using HBP.Data.Module3D;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HBP.Quest
{
    /// <summary>One persistent site buffer per column. Individual renderers retain their global far-transparency sort keys.</summary>
    internal sealed class QuestSiteBatch : IDisposable
    {
        private static readonly int SitesId = Shader.PropertyToID("_Sites");
        private static readonly int FrameId = Shader.PropertyToID("_SiteFrame");

        private static readonly int IndexId = Shader.PropertyToID("_SiteIndex");

        // Amortize buffer and material setup; small columns keep their original renderers.
        private const int MinimumSites = 256;
        private readonly Column3D column;
        private readonly Mesh quad;
        private readonly Material layers, far;
        private readonly GraphicsBuffer buffer;
        private readonly GraphicsBuffer visibleBuffer;
        private readonly int[] visibleIndices;
        private readonly SiteData[] data;
        private readonly Mesh[] originalMeshes;
        private readonly uint[] originalRenderingLayers;
        private readonly Dictionary<Material, Color> colors = new();
        private readonly List<Site> Sites;
        private Bounds bounds;
        private bool dirty = true;
        private int visibleCount;
        private bool positionsDirty = true;

        private struct SiteData
        {
            public Vector4 PositionRadius;
            public Color Color;
        }

        internal static QuestSiteBatch Create(Column3D column)
        {
            if (column?.Sites == null || column.Sites.Count < MinimumSites || !SystemInfo.supportsInstancing || SystemInfo.graphicsShaderLevel < 45) return null;
            var layers = Resources.Load<Shader>("Shaders/QuestSiteLayers");
            // A serialized instancing-enabled material keeps the INSTANCING_ON player variants.
            var far = Resources.Load<Material>("Shaders/QuestSiteFarInstanced");
            if (layers == null || far == null || !layers.isSupported || !far.shader.isSupported) return null;
            // Coplanar sites can have different colors. Preserve the existing renderer's tie
            // order for those layouts; instanced submission orders equal depths differently.
            var positions = new HashSet<Vector3>();
            foreach (var site in column.Sites)
                if (!positions.Add(site.transform.position))
                    return null;
            return new QuestSiteBatch(column, layers, far);
        }

        private QuestSiteBatch(Column3D column, Shader layersShader, Material farTemplate)
        {
            this.column = column;
            Sites = column.Sites;
            data = new SiteData[Sites.Count];
            visibleIndices = new int[Sites.Count];
            originalMeshes = new Mesh[Sites.Count];
            originalRenderingLayers = new uint[Sites.Count];
            try
            {
                quad = new Mesh { name = "Quest site quad" };
                quad.vertices = new[] { new Vector3(-1, -1), new Vector3(1, -1), new Vector3(-1, 1), new Vector3(1, 1) };
                quad.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                // Unity culls/sorts each far renderer using its original sphere bounds.
                quad.bounds = new Bounds(Vector3.zero, 2 * Vector3.one);
                buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Sites.Count, 32);
                visibleBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Sites.Count, sizeof(int));
                layers = new Material(layersShader) { enableInstancing = true };
                far = new Material(farTemplate);
                layers.SetBuffer(SitesId, buffer);
                layers.SetBuffer("_VisibleSites", visibleBuffer);
                far.SetBuffer(SitesId, buffer);
                var properties = new MaterialPropertyBlock();
                for (int i = 0; i < Sites.Count; ++i)
                {
                    var site = Sites[i];
                    var filter = site.GetComponent<MeshFilter>();
                    var renderer = site.GetComponent<Renderer>();
                    originalRenderingLayers[i] = renderer.renderingLayerMask;
                    originalMeshes[i] = filter.sharedMesh;
                    filter.sharedMesh = quad;
                    site.SetPresentationMaterial(far);
                    properties.SetFloat(IndexId, i);
                    renderer.renderingLayerMask = HBP.Rendering.HBPEdgeRendererFeature.QuestFarSiteRenderingLayerMask;
                    renderer.SetPropertyBlock(properties);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void MarkDirty() => dirty = true;

        private void UpdateBuffer()
        {
            var frame = column.transform;
            visibleCount = 0;
            colors.Clear();
            for (int i = 0; i < Sites.Count; ++i)
            {
                var site = Sites[i];
                if (!site) continue;
                var tr = site.transform;
                if (positionsDirty) data[i].PositionRadius = frame.InverseTransformPoint(tr.position);
                if (!site.IsActive) continue;
                var material = site.DisplayMaterial;
                if (!colors.TryGetValue(material, out Color color))
                {
                    color = material.color;
                    if (QualitySettings.activeColorSpace == ColorSpace.Linear) color = color.linear;
                    colors.Add(material, color);
                }

                Vector3 center = data[i].PositionRadius;
                float radius = Mathf.Abs(tr.localScale.x);
                data[i].PositionRadius.w = radius;
                data[i].Color = color;
                Bounds sphere = new(center, Vector3.one * (radius * 2));
                if (visibleCount != 0) bounds.Encapsulate(sphere);
                else bounds = sphere;
                visibleIndices[visibleCount++] = i;
            }

            if (visibleCount > 0)
            {
                buffer.SetData(data);
                visibleBuffer.SetData(visibleIndices, 0, 0, visibleCount);
            }

            positionsDirty = false;
            dirty = false;
        }

        internal void Draw(Camera camera)
        {
            if (dirty) UpdateBuffer();
            if (visibleCount == 0) return;
            var matrix = column.transform.localToWorldMatrix;
            layers.SetMatrix(FrameId, matrix);
            far.SetMatrix(FrameId, matrix);
            // A bounding sphere remains conservative under rotations of the presentation.
            Bounds world = new(matrix.MultiplyPoint3x4(bounds.center), Vector3.one * (2 * bounds.extents.magnitude * Mathf.Abs(column.transform.lossyScale.x)));
            var parameters = new RenderParams(layers)
            {
                camera = camera, worldBounds = world, layer = Sites[0].gameObject.layer,
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
            };
            Graphics.RenderMeshPrimitives(parameters, quad, 0, visibleCount);
        }

        public void Dispose()
        {
            for (int i = 0; i < Sites.Count; ++i)
            {
                var site = Sites[i];
                if (!site || !originalMeshes[i]) continue;
                site.SetPresentationMaterial(null);
                site.GetComponent<MeshFilter>().sharedMesh = originalMeshes[i];
                var renderer = site.GetComponent<Renderer>();
                renderer.renderingLayerMask = originalRenderingLayers[i];
                renderer.SetPropertyBlock(null);
            }

            buffer?.Dispose();
            visibleBuffer?.Dispose();
            if (layers) Object.Destroy(layers);
            if (far) Object.Destroy(far);
            if (quad) Object.Destroy(quad);
        }
    }
}
