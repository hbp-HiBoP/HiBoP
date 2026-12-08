using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace HBP.Data.Module3D
{
    /// <summary>
    /// List of all the objects displayed in the scene
    /// </summary>
    public class DisplayedObjects : MonoBehaviour
    {
        #region Properties

        /// <summary>
        /// Parent scene
        /// </summary>
        [SerializeField] private Base3DScene m_Scene;

        [SerializeField] private Transform m_BrainSurfaceMeshesParent;

        /// <summary>
        /// Parent of surface meshes
        /// </summary>
        public Transform BrainSurfaceMeshesParent
        {
            get { return m_BrainSurfaceMeshesParent; }
            set { m_BrainSurfaceMeshesParent = value; }
        }

        /// <summary>
        /// Parent of the cut meshes
        /// </summary>
        [SerializeField] private Transform m_BrainCutMeshesParent;

        /// <summary>
        /// Parent of the sites
        /// </summary>
        [SerializeField] private Transform m_SitesMeshesParent;

        /// <summary>
        /// List of every patient parents for the sites
        /// </summary>
        private readonly List<Transform> m_PatientParents = new();

        private readonly Dictionary<Transform, List<Core.Object3D.SiteInformation>> m_ElectrodeSites = new();

        /// <summary>
        /// Mesh of the brain surface
        /// </summary>
        public GameObject Brain { get; private set; }

        /// <summary>
        /// Meshes of the cuts
        /// </summary>
        public List<GameObject> BrainCutMeshes { get; private set; } = new List<GameObject>();

        private readonly List<Mesh> m_OwnedCutMeshes = new();
        private Mesh m_OwnedBrainMesh;
        private Mesh m_OwnedSimplifiedMesh;
        private Mesh m_OwnedInvisibleMesh;

        /// <summary>
        /// Mesh of the invisible surface
        /// </summary>
        public GameObject InvisibleBrain { get; private set; }

        /// <summary>
        /// Mesh of the simplified brain
        /// </summary>
        public GameObject SimplifiedBrain { get; private set; }

        /// <summary>
        /// Parent for ROI GameObjects
        /// </summary>
        [SerializeField] protected Transform m_ROIParent;

        /// <summary>
        /// Prefab for the 3D brain mesh part
        /// </summary>
        [SerializeField] private GameObject m_BrainPrefab;

        /// <summary>
        /// Prefab for the 3D simplified brain mesh
        /// </summary>
        [SerializeField] private GameObject m_SimplifiedBrainPrefab;

        /// <summary>
        /// Prefab for the 3D invisible brain mesh
        /// </summary>
        [SerializeField] private GameObject m_InvisibleBrainPrefab;

        /// <summary>
        /// Prefab for the 3D cut
        /// </summary>
        [SerializeField] private GameObject m_CutPrefab;

        /// <summary>
        /// Prefab for the 3D site
        /// </summary>
        [SerializeField] private GameObject m_SitePrefab;

        /// <summary>
        /// Prefab for the ROI
        /// </summary>
        [SerializeField] private GameObject m_ROIPrefab;

        #endregion

        #region Private Methods

        private void Awake()
        {
            // Mark brain mesh as dynamic
            m_BrainPrefab.GetComponent<MeshFilter>().sharedMesh.MarkDynamic();
        }

        private void OnDestroy()
        {
            DestroyOwnedMesh(m_OwnedBrainMesh);
            DestroyOwnedMesh(m_OwnedSimplifiedMesh);
            DestroyOwnedMesh(m_OwnedInvisibleMesh);
            foreach (var mesh in m_OwnedCutMeshes) DestroyOwnedMesh(mesh);
            m_OwnedCutMeshes.Clear();
        }

        private static void DestroyOwnedMesh(Mesh mesh)
        {
            if (Application.isPlaying) Destroy(mesh);
            else DestroyImmediate(mesh);
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Instantiate the gameObjects responsible for the invisible brain
        /// </summary>
        /// <param name="visible">Is the mesh corresponding to the invisible brain visible at instantiation ?</param>
        public void InstantiateInvisibleMesh(bool visible)
        {
            DestroyOwnedMesh(m_OwnedInvisibleMesh);
            if (InvisibleBrain != null)
                Destroy(InvisibleBrain);

            InvisibleBrain = Instantiate(m_InvisibleBrainPrefab, BrainSurfaceMeshesParent);
            m_OwnedInvisibleMesh = InvisibleBrain.GetComponent<MeshFilter>().mesh;
            InvisibleBrain.layer = LayerMask.NameToLayer(Module3DMain.DEFAULT_MESHES_LAYER);
            InvisibleBrain.transform.localScale = Vector3.one;
            InvisibleBrain.transform.localPosition = new Vector3(0, 0, 0);
            InvisibleBrain.SetActive(visible);
        }

        /// <summary>
        /// Instantiate all the gameObjects representing the sites on the scene
        /// </summary>
        /// <param name="implantation">Implantation to be instantiated</param>
        public void InstantiateImplantation(Core.Object3D.Implantation3D implantation)
        {
            foreach (Transform sitePatient in m_SitesMeshesParent)
            {
                Destroy(sitePatient.gameObject);
            }

            m_PatientParents.Clear();
            m_ElectrodeSites.Clear();

            if (implantation == null)
            {
                foreach (Column3D column in m_Scene.Columns) column.UpdateSites(null, this);
                return;
            }

            int siteIndex = 0;
            foreach (var patient in m_Scene.Visualization.Patients)
            {
                GameObject sitePatient = new(patient.ID);
                sitePatient.transform.SetParent(m_SitesMeshesParent);
                sitePatient.transform.localPosition = Vector3.zero;
                m_PatientParents.Add(sitePatient.transform);
                var siteInfos = implantation.GetSitesOfPatient(patient);
                // Instantiate electrodes containers
                Dictionary<string, Transform> electrodeTransforms = new();
                var electrodes = siteInfos.Select(s => s.Electrode).Distinct();
                foreach (var electrode in electrodes)
                {
                    GameObject electrodeGameObject = new(electrode);
                    electrodeGameObject.transform.SetParent(sitePatient.transform);
                    electrodeGameObject.transform.localPosition = Vector3.zero;
                    electrodeTransforms.Add(electrode, electrodeGameObject.transform);
                    m_ElectrodeSites.Add(electrodeGameObject.transform, new());
                }

                // Instantiate sites
                foreach (var siteInfo in implantation.GetSitesOfPatient(patient))
                {
                    m_ElectrodeSites[electrodeTransforms[siteInfo.Electrode]].Add(new Core.Object3D.SiteInformation
                    {
                        Patient = patient, Name = siteInfo.Name, Index = siteIndex++,
                        SiteData = siteInfo.SiteData, DefaultPosition = siteInfo.UnityPosition
                    });
                }
            }

            foreach (Column3D column in m_Scene.Columns)
            {
                column.UpdateSites(implantation, this);
            }

            m_Scene.ROIManager.UpdateROIMasks();
            m_Scene.RestoreSitePlacement(m_Scene.SitePlacement);
        }

        internal List<Core.Object3D.Site> InstantiateColumnSites(Transform parent, int layer, int count)
        {
            var sites = new List<Core.Object3D.Site>(count);
            foreach (Transform source in m_PatientParents)
            {
                // Clone only the patient and electrode transforms. The immutable site information
                // is shared, while each displayed column owns its interactive renderers and state.
                Transform patient = Instantiate(source, parent);
                patient.name = source.name;
                for (int i = 0; i < source.childCount; i++)
                {
                    Transform electrode = patient.GetChild(i);
                    foreach (var info in m_ElectrodeSites[source.GetChild(i)])
                    {
                        var instance = Instantiate(m_SitePrefab, electrode);
                        instance.name = info.Name;
                        instance.layer = layer;
                        instance.transform.localPosition = info.DefaultPosition;
                        instance.GetComponent<MeshFilter>().sharedMesh = Core.Object3D.SharedMeshes.Site;
                        var site = instance.GetComponent<Core.Object3D.Site>();
                        site.Information = info;
                        site.IsActive = true;
                        sites.Add(site);
                    }
                }
            }

            return sites;
        }

        /// <summary>
        /// Instantiate the brain mesh
        /// </summary>
        public void InstantiateBrain()
        {
            DestroyOwnedMesh(m_OwnedBrainMesh);
            if (Brain != null)
                Destroy(Brain);

            Brain = Instantiate(m_BrainPrefab, BrainSurfaceMeshesParent);
            m_OwnedBrainMesh = Brain.GetComponent<MeshFilter>().mesh;
            Brain.GetComponent<Renderer>().sharedMaterial = m_Scene.BrainMaterials.BrainMaterial;
            Brain.GetComponent<MeshFilter>().mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            Brain.transform.localPosition = Vector3.zero;
            Brain.layer = LayerMask.NameToLayer(Module3DMain.HIDDEN_MESHES_LAYER);
            Brain.SetActive(true);
        }

        /// <summary>
        /// Instantiate the simplified brain mesh
        /// </summary>
        public void InstantiateSimplifiedBrain()
        {
            DestroyOwnedMesh(m_OwnedSimplifiedMesh);
            if (SimplifiedBrain != null)
                Destroy(SimplifiedBrain);

            SimplifiedBrain = Instantiate(m_SimplifiedBrainPrefab, BrainSurfaceMeshesParent);
            m_OwnedSimplifiedMesh = SimplifiedBrain.GetComponent<MeshFilter>().mesh;
            SimplifiedBrain.transform.localPosition = Vector3.zero;
            SimplifiedBrain.layer = LayerMask.NameToLayer(Module3DMain.HIDDEN_MESHES_LAYER);
            SimplifiedBrain.SetActive(true);
        }

        /// <summary>
        /// Instantiate the gameObject for a new cut in the scene
        /// </summary>
        public void InstantiateCut()
        {
            GameObject cut = Instantiate(m_CutPrefab, m_BrainCutMeshesParent);
            MeshFilter meshFilter = cut.GetComponent<MeshFilter>();
            Mesh cutMesh = meshFilter.sharedMesh != null ? Instantiate(meshFilter.sharedMesh) : new Mesh();
            meshFilter.sharedMesh = cutMesh;
            m_OwnedCutMeshes.Add(cutMesh);
            cut.GetComponent<Renderer>().sharedMaterial = m_Scene.BrainMaterials.CutMaterial;
            cut.layer = LayerMask.NameToLayer(Module3DMain.HIDDEN_MESHES_LAYER);
            cut.transform.localPosition = Vector3.zero;
            BrainCutMeshes.Add(cut);
        }

        public void RemoveCut(int index)
        {
            DestroyOwnedMesh(m_OwnedCutMeshes[index]);
            m_OwnedCutMeshes.RemoveAt(index);
            if (Application.isPlaying) Destroy(BrainCutMeshes[index]);
            else DestroyImmediate(BrainCutMeshes[index]);
            BrainCutMeshes.RemoveAt(index);
        }

        /// <summary>
        /// Instantiate a ROI on the scene
        /// </summary>
        /// <returns>The ROI object that has been instantiated</returns>
        public ROI InstantiateROI()
        {
            return Instantiate(m_ROIPrefab, m_ROIParent).GetComponent<ROI>();
        }

        #endregion
    }
}
