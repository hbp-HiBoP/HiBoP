using System.Collections.Generic;
using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Events;
using HBP.Core.Interfaces;
using HBP.Core.Tools;

namespace HBP.Core.Object3D
{
    /// <summary>
    /// Class containing information about a site
    /// </summary>
    /// <remarks>
    /// The information available in this class does not depend on which column the site is
    /// One instance of this class is required per site in the scene
    /// </remarks>
    public class SiteInformation
    {
        #region Properties

        /// <summary>
        /// Reference to the site data of this site
        /// </summary>
        public Data.Site SiteData { get; set; }

        /// <summary>
        /// Reference to the patient this site belongs to
        /// </summary>
        public Data.Patient Patient { get; set; }

        /// <summary>
        /// Raw name of the site (as read in the implantation file)
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Global Index of the site (same index as in the raw site list)
        /// </summary>
        public int Index { get; set; }

        /// <summary>
        /// ID of the patient this site belongs to
        /// </summary>
        public string PatientID
        {
            get { return Patient.ID; }
        }

        /// <summary>
        /// Full ID of this site
        /// </summary>
        private string m_CachedPatientID, m_CachedName, m_FullID;

        public string FullID
        {
            get
            {
                string patientID = PatientID;
                if (m_FullID == null || m_CachedPatientID != patientID || m_CachedName != Name)
                {
                    m_CachedPatientID = patientID;
                    m_CachedName = Name;
                    m_FullID = patientID + "_" + Name;
                }

                return m_FullID;
            }
        }

        public string FullName
        {
            get { return Patient.Name + "_" + Name; }
        }

        /// <summary>
        /// Format the name of the string with information from the patient it is from in order to display it properly
        /// </summary>
        public string DisplayedName
        {
            get { return Name + " (" + Patient.Name + ")"; }
        }

        /// <summary>
        /// Initial position of this site in the Unity left-handed reference system.
        /// </summary>
        public Vector3 DefaultPosition { get; set; }

        #endregion
    }

    /// <summary>
    /// This class describes the current state of the site
    /// </summary>
    /// <remarks>
    /// The information avaiable in this class depends on which column the site is
    /// Each instance of the <see cref="Site"/> class has its own instance of this class
    /// </remarks>
    public enum SiteStateChangeKind : byte
    {
        Other,
        Color,
        Presentation,
        ScientificMask
    }

    public class SiteState
    {
        /// <summary>Raised synchronously after a requested site color changes.</summary>
        private GenericEvent<SiteState> m_OnColorChanged;

        public GenericEvent<SiteState> OnColorChanged => m_OnColorChanged ??= new();

        private SiteStateChangeKind m_CurrentChangeKind;

        /// <summary>The innermost site-state change whose listeners are currently running.</summary>
        public SiteStateChangeKind CurrentChangeKind => m_CurrentChangeKind;

        /// <summary>True only while color listeners for the innermost change are running.</summary>
        public bool IsColorChangeInProgress => m_CurrentChangeKind == SiteStateChangeKind.Color;

        #region Properties

        /// <summary>
        /// Default color of any site
        /// </summary>
        public static Color DefaultColor = new(0.53f, 0.15f, 0.15f);

        /// <summary>Prepared scientific exclusion shared by native updates and snapshot capture.</summary>
        public bool IsEffectivelyMasked(bool roiActive) => IsMasked || IsBlackListed || (IsOutOfROI && roiActive) || !IsFiltered;

        /// <summary>
        /// Is the site completely masked ?
        /// </summary>
        /// <remarks>
        /// Usually, that means this site contains no activity value
        /// </remarks>
        public bool IsMasked { get; set; }

        /// <summary>
        /// Is the site out of the selected ROI ?
        /// </summary>
        public bool IsOutOfROI { get; set; }

        private bool m_IsFiltered = true;

        /// <summary>
        /// Is the site filtered (using the site list on the right)
        /// </summary>
        public bool IsFiltered
        {
            get { return m_IsFiltered; }
            set
            {
                if (m_IsFiltered == value) return;
                m_IsFiltered = value;
                NotifyStateChanged(SiteStateChangeKind.ScientificMask);
            }
        }

        private bool m_IsBlackListed;

        /// <summary>
        /// Is the site blacklisted ?
        /// </summary>
        public bool IsBlackListed
        {
            get { return m_IsBlackListed; }
            set
            {
                if (m_IsBlackListed == value) return;
                m_IsBlackListed = value;
                NotifyStateChanged(SiteStateChangeKind.ScientificMask);
            }
        }

        private bool m_IsHighlighted;

        /// <summary>
        /// Is the site highlighted ?
        /// </summary>
        public bool IsHighlighted
        {
            get { return m_IsHighlighted; }
            set
            {
                m_IsHighlighted = value;
                NotifyStateChanged(SiteStateChangeKind.Presentation);
            }
        }

        private Color m_Color = DefaultColor;

        /// <summary>
        /// Color of the site (the color will be applied if the site is in a regular state)
        /// </summary>
        public Color Color
        {
            get { return m_Color; }
            set
            {
                bool changed = m_Color != value;
                m_Color = value;
                if (changed) m_OnColorChanged?.Invoke(this);
                NotifyStateChanged(SiteStateChangeKind.Color);
            }
        }

        /// <summary>
        /// Labels of the site
        /// </summary>
        public List<string> Labels { get; set; } = new List<string>();

        #endregion

        #region Events

        /// <summary>
        /// Event called when changing any parameter of this class
        /// </summary>
        public UnityEvent OnChangeState = new();

        #endregion

        #region Public Methods

        /// <summary>
        /// Add a new label (if the label is not already in the list)
        /// </summary>
        /// <param name="label">Label to be added</param>
        public void AddLabel(string label)
        {
            if (!Labels.Contains(label))
            {
                Labels.Add(label);
                NotifyStateChanged(SiteStateChangeKind.Presentation);
            }
        }

        /// <summary>
        /// Remove a label from the list
        /// </summary>
        /// <param name="label">Label to be removed</param>
        public void RemoveLabel(string label)
        {
            Labels.Remove(label);
            NotifyStateChanged(SiteStateChangeKind.Presentation);
        }

        /// <summary>
        /// Remove all labels
        /// </summary>
        public void RemoveAllLabels()
        {
            Labels.Clear();
            NotifyStateChanged(SiteStateChangeKind.Presentation);
        }

        /// <summary>
        /// Copy a state to this state
        /// </summary>
        /// <param name="state">State to be copied</param>
        public void ApplyState(SiteState state)
        {
            ApplyState(state.IsBlackListed, state.IsHighlighted, state.Color, state.Labels);
        }

        /// <summary>
        /// Set all values of the state at once
        /// </summary>
        /// <param name="blacklisted">Is the site blacklisted ?</param>
        /// <param name="highlighted">Is the site highlighted ?</param>
        /// <param name="color">Color of the site</param>
        /// <param name="labels">Labels of the site</param>
        public void ApplyState(bool blacklisted, bool highlighted, Color color, IEnumerable<string> labels)
        {
            bool scientificMaskChanged = m_IsBlackListed != blacklisted;
            m_IsBlackListed = blacklisted;
            m_IsHighlighted = highlighted;
            m_Color = color;
            Labels = labels.ToList();
            NotifyStateChanged(scientificMaskChanged ? SiteStateChangeKind.ScientificMask : SiteStateChangeKind.Presentation);
        }

        /// <summary>Apply one synchronized site assignment with a single change event.</summary>
        public void ApplySynchronizedState(bool filtered, bool blacklisted, bool highlighted, Color color, IReadOnlyList<string> labels)
        {
            if (m_IsFiltered == filtered && m_IsBlackListed == blacklisted && m_IsHighlighted == highlighted && m_Color == color && Labels.SequenceEqual(labels)) return;
            bool scientificMaskChanged = m_IsFiltered != filtered || m_IsBlackListed != blacklisted;
            m_IsFiltered = filtered;
            m_IsBlackListed = blacklisted;
            m_IsHighlighted = highlighted;
            m_Color = color;
            Labels = labels.ToList();
            NotifyStateChanged(scientificMaskChanged ? SiteStateChangeKind.ScientificMask : SiteStateChangeKind.Presentation);
        }

        /// <summary>Stages a complete filter mask before notifying any site-state listeners.</summary>
        public static void ApplyFilteredStateBatch(IEnumerable<(SiteState State, bool Included)> assignments)
        {
            if (assignments == null) throw new ArgumentNullException(nameof(assignments));
            var staged = new List<(SiteState State, bool Included)>();
            var seen = new HashSet<SiteState>();
            foreach ((SiteState state, bool included) in assignments)
            {
                if (state == null) throw new ArgumentException("A filter-mask assignment requires a site state.", nameof(assignments));
                if (!seen.Add(state)) throw new ArgumentException("A filter-mask batch cannot assign a site state more than once.", nameof(assignments));
                staged.Add((state, included));
            }

            var changes = staged.Where(change => change.State.m_IsFiltered != change.Included).ToArray();
            foreach ((SiteState state, bool included) in changes) state.m_IsFiltered = included;
            foreach ((SiteState state, _) in changes) state.NotifyStateChanged(SiteStateChangeKind.ScientificMask);
        }

        public void ApplySpecificState(bool importHighlighted, bool isHighlighted, bool importBlacklisted, bool isBlacklisted, bool importColor, Color color, bool importLabels, IEnumerable<string> labels, bool mergeLabels = false)
        {
            bool previousBlacklisted = m_IsBlackListed;
            if (importHighlighted && m_IsHighlighted != isHighlighted)
                m_IsHighlighted = isHighlighted;

            if (importBlacklisted && m_IsBlackListed != isBlacklisted)
                m_IsBlackListed = isBlacklisted;

            if (importColor && m_Color != color)
                m_Color = color;

            if (importLabels)
            {
                if (mergeLabels)
                {
                    foreach (var label in labels)
                    {
                        if (!Labels.Contains(label))
                        {
                            Labels.Add(label);
                        }
                    }
                }
                else
                {
                    Labels = labels.ToList();
                }
            }

            NotifyStateChanged(previousBlacklisted != m_IsBlackListed ? SiteStateChangeKind.ScientificMask : SiteStateChangeKind.Presentation);
        }

        private void NotifyStateChanged(SiteStateChangeKind changeKind)
        {
            SiteStateChangeKind previousChangeKind = m_CurrentChangeKind;
            m_CurrentChangeKind = changeKind;
            try
            {
                OnChangeState.Invoke();
            }
            finally
            {
                m_CurrentChangeKind = previousChangeKind;
            }
        }

        #endregion
    }

    /// <summary>
    /// Class defining a site in the scene
    /// </summary>
    public class Site : MonoBehaviour, IConfigurable
    {
        private MeshRenderer m_Renderer;
        private Material m_DisplayMaterial;
        private Material m_PresentationMaterial;
        private MeshRenderer SiteRenderer => m_Renderer != null ? m_Renderer : m_Renderer = GetComponent<MeshRenderer>();

        /// <summary>The scientifically assigned appearance, including when a presentation renders it in a batch.</summary>
        public Material DisplayMaterial
        {
            get => m_PresentationMaterial != null ? m_DisplayMaterial : SiteRenderer.sharedMaterial;
            set
            {
                if (m_PresentationMaterial != null) m_DisplayMaterial = value;
                else SiteRenderer.sharedMaterial = value;
            }
        }

        public void SetPresentationMaterial(Material material)
        {
            if (m_PresentationMaterial == material) return;
            if (m_PresentationMaterial == null) m_DisplayMaterial = SiteRenderer.sharedMaterial;
            m_PresentationMaterial = material;
            SiteRenderer.sharedMaterial = material != null ? material : m_DisplayMaterial;
            if (material == null) m_DisplayMaterial = null;
        }

        #region Properties

        /// <summary>
        /// Has this site been initialized ?
        /// </summary>
        private bool m_IsInitialized = false;

        bool m_IsActive;

        /// <summary>
        /// Is this site active ?
        /// </summary>
        public bool IsActive
        {
            get
            {
                if (!m_IsInitialized)
                {
                    m_IsActive = gameObject.activeSelf;
                    m_IsInitialized = true;
                }

                return m_IsActive;
            }
            set
            {
                m_IsActive = value;
                gameObject.SetActive(value);
            }
        }

        private bool m_IsSelected;

        /// <summary>
        /// Is the site selected ?
        /// </summary>
        public bool IsSelected
        {
            get { return m_IsSelected; }
            set
            {
                if (m_IsSelected != value)
                {
                    m_IsSelected = value;
                    OnSelectSite.Invoke(value);
                }
            }
        }

        public void RequestSelection() => OnSelectionRequested.Invoke();

        /// <summary>
        /// Information about this site (common to all sites with the same ID in the scene)
        /// </summary>
        private SiteInformation m_Information;

        public SiteInformation Information
        {
            get => m_Information ??= new();
            set => m_Information = value;
        }

        /// <summary>
        /// State of this site (one per site)
        /// </summary>
        private SiteState m_State;

        public SiteState State
        {
            get => m_State ??= new();
            set => m_State = value;
        }

        /// <summary>
        /// Configuration of this site
        /// </summary>
        private Data.SiteConfiguration m_Configuration;

        public Data.SiteConfiguration Configuration
        {
            get => m_Configuration ??= new();
            set => m_Configuration = value;
        }

        /// <summary>
        /// Associated data
        /// </summary>
        public Data.BlocChannelData Data { get; set; }

        /// <summary>
        /// Associated data statistics
        /// </summary>
        public Data.BlocChannelStatistics Statistics { get; set; }

        #endregion

        #region Events

        /// <summary>
        /// Event called when selecting or unselecting this site
        /// </summary>
        public GenericEvent<bool> OnSelectSite = new();

        [HideInInspector] public UnityEvent OnSelectionRequested = new();

        /// <summary>
        /// Event called when loading or reseting the configuration of this site
        /// </summary>
        public UnityEvent OnChangeConfiguration = new();

        #endregion

        #region Public Methods

        /// <summary>
        /// Load a configuration to this site from the configuration in the associated visualization
        /// </summary>
        /// <param name="firstCall">Has this method not been called by another load method ?</param>
        public void LoadConfiguration(bool firstCall = true)
        {
            if (firstCall) ResetConfiguration();
            State.IsBlackListed = Configuration.IsBlacklisted;
            State.IsHighlighted = Configuration.IsHighlighted;
            State.Color = Configuration.Color;
            State.Labels = Configuration.Labels.ToList();

            OnChangeConfiguration.Invoke();
        }

        /// <summary>
        /// Save the configuration of this site to the configuration in the associated visualization
        /// </summary>
        public void SaveConfiguration()
        {
            Configuration.IsBlacklisted = State.IsBlackListed;
            Configuration.IsHighlighted = State.IsHighlighted;
            Configuration.Color = State.Color;
            Configuration.Labels = State.Labels.ToArray();
        }

        /// <summary>
        /// Reset the configuration of this site
        /// </summary>
        public void ResetConfiguration()
        {
            State.IsBlackListed = false;
            State.IsHighlighted = false;
            State.Color = SiteState.DefaultColor;
            State.Labels = new List<string>();

            OnChangeConfiguration.Invoke();
        }

        #endregion
    }
}
