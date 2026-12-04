using UnityEngine.Events;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using HBP.Core.Enums;
using HBP.Core.Exceptions;
using HBP.Core.Data;
using HBP.Core.Preferences;

namespace HBP.Data.Module3D
{
    /// <summary>
    /// Class responsible for managing the MRIs of the scene
    /// </summary>
    /// <remarks>
    /// This class can load and store meshes for the corresponding scene.
    /// It is also used to select which MRI to display on the scene and to configure the calibration parameters of the selected MRI.
    /// </remarks>
    public class MRIManager : MonoBehaviour
    {
        /// <summary>Raised when the selected MRI resource changes.</summary>
        public UnityEvent OnResourceSelectionChanged { get; } = new();

        #region Properties

        /// <summary>
        /// Parent scene of the manager
        /// </summary>
        [SerializeField] private Base3DScene m_Scene;

        /// <summary>
        /// Component containing references to GameObjects of the 3D scene
        /// </summary>
        [SerializeField] private DisplayedObjects m_DisplayedObjects;

        /// <summary>
        /// List of the MRIs of the scene
        /// </summary>
        public List<Core.Object3D.MRI3D> MRIs { get; set; } = new List<Core.Object3D.MRI3D>();

        /// <summary>
        /// List of loaded MRIs
        /// </summary>
        public List<Core.Object3D.MRI3D> LoadedMRIs
        {
            get { return (from mri in MRIs where mri.IsLoaded select mri).ToList(); }
        }

        /// <summary>
        /// Anatomical MRIs belonging to the patient, excluding the shared MNI volume.
        /// </summary>
        public List<Core.Object3D.MRI3D> PatientMRIs => MRIs.Where(mri => mri != null && !mri.HasBeenLoadedOutside).ToList();

        /// <summary>
        /// Selected MRI3D ID
        /// </summary>
        public int SelectedMRIID { get; private set; }

        /// <summary>
        /// Selected MRI3D
        /// </summary>
        public Core.Object3D.MRI3D SelectedMRI
        {
            get { return MRIs[SelectedMRIID]; }
        }

        /// <summary>
        /// List of the preloaded MRIs of the scene
        /// </summary>
        public Dictionary<Patient, List<Core.Object3D.MRI3D>> PreloadedMRIs { get; set; } = new Dictionary<Patient, List<Core.Object3D.MRI3D>>();

        /// <summary>
        /// Min calibration factor (between 0 and 1)
        /// </summary>
        public float MRICalMinFactor { get; private set; } = 0.0f;

        /// <summary>
        /// Max calibration factor (between 0 and 1)
        /// </summary>
        public float MRICalMaxFactor { get; private set; } = 1.0f;

        /// <summary>
        /// Center of the loaded mri
        /// </summary>
        public Vector3 VolumeCenter { get; private set; } = new Vector3(0, 0, 0);

        #endregion

        #region Public Methods

        /// <summary>
        /// Add a MRI to the MRI manager
        /// </summary>
        /// <param name="mri">MRI to be added</param>
        public void Add(MRI mri)
        {
            if (mri.IsUsable)
            {
                Core.Object3D.MRI3D mri3D = new(mri, PersistentDataManager.UserPreferences.Data.Anatomic.MRIPreloading);
                if (PersistentDataManager.UserPreferences.Data.Anatomic.MRIPreloading)
                {
                    if (mri3D.IsLoaded)
                    {
                        MRIs.Add(mri3D);
                    }
                    else
                    {
                        throw new CanNotLoadNIIFile(mri.File);
                    }
                }
                else
                {
                    string name = !string.IsNullOrEmpty(m_Scene.Visualization.Configuration.MeshName) ? m_Scene.Visualization.Configuration.MeshName : m_Scene.Type == SceneType.SinglePatient ? "Preimplantation" : "MNI";
                    if (mri3D.Name == name) mri3D.Load();
                    MRIs.Add(mri3D);
                }
            }
        }

        /// <summary>
        /// Add a MRI to the MRI manager preloaded MRIs
        /// </summary>
        /// <param name="mri">MRI to be added</param>
        public void AddPreloaded(MRI mri, Patient patient)
        {
            if (mri.IsUsable)
            {
                if (!PreloadedMRIs.ContainsKey(patient)) PreloadedMRIs.Add(patient, new List<Core.Object3D.MRI3D>());
                PreloadedMRIs[patient].Add(new Core.Object3D.MRI3D(mri, true));
            }
        }

        /// <summary>
        /// Set the calibration values
        /// </summary>
        /// <param name="min">Min calibration value</param>
        /// <param name="max">Max calibration value</param>
        public void SetCalValues(float min, float max)
        {
            if (min != MRICalMinFactor || max != MRICalMaxFactor)
            {
                MRICalMinFactor = min;
                MRICalMaxFactor = max;
                m_Scene.SceneInformation.BaseCutTexturesNeedUpdate = true;
                m_Scene.OnSharedStateChanged.Invoke();
            }
        }

        /// <summary>
        /// Set the MRI to be used
        /// </summary>
        /// <param name="mriName">Name of the MRI to be used</param>
        public void Select(string mriName, bool onlyIfAlreadyLoaded = false)
        {
            int mriID = MRIs.FindIndex(m => m.Name == mriName);
            if (mriID == -1 || (onlyIfAlreadyLoaded && !MRIs[mriID].IsLoaded)) mriID = 0;

            bool selectionChanged = SelectedMRIID != mriID;
            if (!selectionChanged && m_Scene.ActivityProjectionGrid != null) return;
            SelectedMRIID = mriID;
            if (selectionChanged) OnResourceSelectionChanged.Invoke();
            VolumeCenter = SelectedMRI.Volume.Center;
            m_Scene.SceneInformation.GeometryNeedsUpdate = true;
            m_Scene.InvalidateProjectionGrid();
            Module3DMain.OnRequestUpdateInToolbar.Invoke();
        }

        /// <summary>Select an exact resource from the prepared scene without name fallback.</summary>
        public void SelectPrepared(Core.Object3D.MRI3D mri)
        {
            int index = MRIs.FindIndex(item => ReferenceEquals(item, mri));
            if (index < 0 || !MRIs[index].IsLoaded) throw new System.InvalidOperationException("Prepared MRI is unavailable.");
            if (SelectedMRIID == index) return;
            SelectedMRIID = index;
            OnResourceSelectionChanged.Invoke();
            VolumeCenter = SelectedMRI.Volume.Center;
            m_Scene.SceneInformation.GeometryNeedsUpdate = true;
            m_Scene.InvalidateProjectionGrid();
            Module3DMain.OnRequestUpdateInToolbar.Invoke();
        }

        /// <summary>
        /// Load every MRI that has not been loaded yet
        /// </summary>
        public void LoadMissing()
        {
            foreach (var mri in MRIs.Distinct())
            {
                if (!mri.IsLoaded) mri.Load();
                if (!mri.IsLoaded) throw new System.IO.IOException($"Unable to prepare MRI '{mri.Name}'.");
            }
        }

        #endregion
    }
}
