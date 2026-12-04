using UnityEngine.Events;
using System.Collections.Generic;
using UnityEngine;
using HBP.Core.Enums;
using HBP.Core.Exceptions;

namespace HBP.Data.Module3D
{
    /// <summary>
    /// Class responsible for managing the implantations of the scene
    /// </summary>
    /// <remarks>
    /// This class can load and store implantations for the corresponding scene.
    /// It is also used to select which implantation to display on the scene and to compare sites.
    /// </remarks>
    public class ImplantationManager : MonoBehaviour
    {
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
        /// List of the implantation3Ds of the scene
        /// </summary>
        public List<Core.Object3D.Implantation3D> Implantations { get; } = new List<Core.Object3D.Implantation3D>();

        /// <summary>
        /// Selected implantation3D ID
        /// </summary>
        private int m_SelectedImplantationID;

        public int SelectedImplantationID
        {
            get => m_SelectedImplantationID;
            set
            {
                if (m_SelectedImplantationID == value) return;
                m_SelectedImplantationID = value;
                OnResourceSelectionChanged.Invoke();
            }
        }

        /// <summary>Raised when the selected prepared implantation resource changes.</summary>
        public UnityEvent OnResourceSelectionChanged { get; } = new();

        /// <summary>
        /// Selected implantation3D
        /// </summary>
        public Core.Object3D.Implantation3D SelectedImplantation
        {
            get { return Implantations.Count > 0 ? Implantations[SelectedImplantationID] : null; }
        }

        /// <summary>
        /// Site to compare with when using the comparing site feature
        /// </summary>
        public Core.Object3D.Site SiteToCompare { get; private set; }

        /// <summary>Restore the comparison target from an already validated prepared scene.</summary>
        public void SetComparisonSiteForSynchronization(Core.Object3D.Site site)
        {
            SiteToCompare = site;
            m_ComparingSites = site != null;
        }

        private bool m_ComparingSites;

        /// <summary>
        /// Are we comparing sites ?
        /// </summary>
        public bool ComparingSites
        {
            get { return m_ComparingSites; }
            set
            {
                m_ComparingSites = value;
                if (m_ComparingSites)
                {
                    SiteToCompare = m_Scene.SelectedColumn.SelectedSite;
                }
                else
                {
                    SiteToCompare = null;
                }
            }
        }

        #endregion

        #region Private Methods

        #endregion

        #region Public Methods

        /// <summary>
        /// Add a new implantation to the manager
        /// </summary>
        /// <param name="name">Name of the implantation</param>
        /// <param name="pts">List of pts files (one by patient)</param>
        /// <param name="marsAtlas">List of Mars Atlas files (one by patient)</param>
        /// <param name="patientIDs">List of patients IDs</param>
        public void Add(string name, List<Core.Object3D.Implantation3D.SiteInfo> siteInfos, IEnumerable<Core.Data.Patient> patients)
        {
            Core.Object3D.Implantation3D implantation3D = new(name, siteInfos, patients);
            if (implantation3D.IsLoaded)
            {
                Implantations.Add(implantation3D);
            }
            else
            {
                throw new CanNotLoadImplantation(name);
            }
        }

        /// <summary>
        /// Set the implantation to be used
        /// </summary>
        /// <param name="implantationName">Name of the implantation to use</param>
        public void Select(string implantationName)
        {
            int implantationID = Implantations.FindIndex(i => i.Name == implantationName);
            int index = implantationID > 0 ? implantationID : 0;
            if (SelectedImplantationID == index && m_Scene.SceneInformation.CompletelyLoaded) return;
            SelectedImplantationID = index;
            RebuildSites(SelectedImplantation);
            if (m_Scene.ColumnsIEEG.Exists(column => column.CorrelationBySitePair.Count > 0 || column.CorrelationMeanBySitePair.Count > 0)) m_Scene.ResetCorrelations();

            m_Scene.InvalidateActivityField();
        }

        /// <summary>Select the exact implantation bound to a prepared scene delivery.</summary>
        public void SelectPrepared(Core.Object3D.Implantation3D implantation)
        {
            int index = Implantations.FindIndex(item => ReferenceEquals(item, implantation));
            if (index < 0) throw new System.ArgumentException("Implantation is outside the prepared scene.", nameof(implantation));
            if (SelectedImplantationID == index) return;
            SelectedImplantationID = index;
            RebuildSites(implantation);
            if (m_Scene.ColumnsIEEG.Exists(column => column.CorrelationBySitePair.Count > 0 || column.CorrelationMeanBySitePair.Count > 0)) m_Scene.ResetCorrelations();
            m_Scene.InvalidateActivityField();
        }

        private void RebuildSites(Core.Object3D.Implantation3D implantation)
        {
            string selectedId = m_Scene.SelectedSite?.Information.FullID;
            bool wasComparing = SiteToCompare;
            SetComparisonSiteForSynchronization(null);
            m_DisplayedObjects.InstantiateImplantation(implantation);
            m_Scene.RestoreSiteSelection(selectedId, wasComparing);
        }

        /// <summary>
        /// Display information about the site under the mouse
        /// </summary>
        /// <param name="canDisplay">Is a site under the mouse ?</param>
        /// <param name="column">Column on which the raycast is performed</param>
        /// <param name="hit">RaycastHit of the raycast</param>
        public Core.Object3D.SiteInfo GetSiteInformation(Core.Object3D.Site site, Column3D column, Vector2 screenPosition = default)
        {
            if (site != null)
            {
                // Compute each required variable
                int siteID = site.Information.Index;
                string CCEPLatency = "none", CCEPAmplitude = "none";
                float iEEGActivity = -1;
                string iEEGUnit = "";
                // CCEP
                if (column is Column3DCCEP ccepColumn)
                {
                    CCEPLatency = ccepColumn.Latencies[siteID].ToString();
                    CCEPAmplitude = ccepColumn.Amplitudes[siteID].ToString();
                }

                // iEEG
                if (column is Column3DDynamic columnIEEG)
                {
                    iEEGUnit = columnIEEG.ActivityUnitsBySiteID[siteID];
                    iEEGActivity = columnIEEG.CurrentProjectionSample.Evaluate(columnIEEG.ActivityValuesBySiteID[siteID]);
                }
                else if (column is Column3DStatic columnStatic)
                {
                    iEEGUnit = "";
                    iEEGActivity = columnStatic.ActivityValuesByLabelIDBySiteID[siteID][columnStatic.SelectedLabelIndex];
                }

                // Send Event
                SiteInformationDisplayMode displayMode;
                if (m_Scene.HasProjectedActivity)
                {
                    if (column is Column3DCCEP)
                    {
                        displayMode = SiteInformationDisplayMode.CCEP;
                    }
                    else if (column is Column3DIEEG || column is Column3DStatic)
                    {
                        displayMode = SiteInformationDisplayMode.IEEG;
                    }
                    else
                    {
                        displayMode = SiteInformationDisplayMode.Anatomy;
                    }
                }
                else
                {
                    displayMode = SiteInformationDisplayMode.Anatomy;
                }

                return new Core.Object3D.SiteInfo(site, true, screenPosition, displayMode, iEEGActivity.ToString("0.00"), iEEGUnit, CCEPAmplitude, CCEPLatency);
            }
            else
            {
                return new Core.Object3D.SiteInfo(null, false, screenPosition);
            }
        }

        #endregion
    }
}
