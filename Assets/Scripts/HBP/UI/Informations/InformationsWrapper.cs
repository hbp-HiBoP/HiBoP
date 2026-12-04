using UnityEngine;
using System.Collections.Generic;
using System.Linq;
using HBP.Data.Informations;
using UnityEngine.UI.Extensions;
using UnityEngine.Events;
using HBP.Data.Module3D;
using HBP.UI.Tools;
using HBP.Core.Preferences;
using HBP.Core.Object3D;
using HBP.Sync.Scene;
using HBP.UI.Module3D;
using System;
using HBP.Core.Tools;

namespace HBP.UI.Informations
{
    public class InformationsWrapper : MonoBehaviour
    {
        #region Properties

        [SerializeField] Base3DScene m_Scene;

        public Base3DScene Scene
        {
            get { return m_Scene; }
            set
            {
                if (SetPropertyUtility.SetClass(ref m_Scene, value))
                {
                    SetBase3DScene();
                }
            }
        }

        [SerializeField] Dictionary<Column3D, Column> m_ColumnDataBy3DColumn = new();

        [SerializeField] Texture2D m_ColorMap;

        public Texture2D ColorMap
        {
            get { return m_ColorMap; }
            set
            {
                if (SetPropertyUtility.SetClass(ref m_ColorMap, value))
                {
                    SetColorMap();
                }
            }
        }

        [SerializeField] bool m_Minimized;

        public bool Minimized
        {
            get { return m_Minimized; }
            set
            {
                if (SetPropertyUtility.SetStruct(ref m_Minimized, value))
                {
                    SetMinimized();
                }
            }
        }

        [SerializeField] UnityEvent m_OnExpand;

        public UnityEvent OnExpand
        {
            get { return m_OnExpand; }
        }

        [SerializeField] UnityEvent m_OnMinimize;

        public UnityEvent OnMinimize
        {
            get { return m_OnMinimize; }
        }

        [SerializeField] BoolEvent m_OnChangeMinimized = new();

        public BoolEvent OnChangeMinimized
        {
            get { return m_OnChangeMinimized; }
        }

        internal string ColumnIdFor(Column column) => m_ColumnDataBy3DColumn.FirstOrDefault(pair => ReferenceEquals(pair.Value, column)).Key?.ColumnData.ID ?? "";

        public ChannelInformations ChannelInformations;
        public GridInformations GridInformations;

        [SerializeField] Texture2DEvent m_OnChangeColorMap;

        public Texture2DEvent OnChangeColorMap
        {
            get { return m_OnChangeColorMap; }
        }

        internal InformationPresentation Presentation { get; private set; }
        bool m_RequestSceneDataUpdate;
        bool m_RequestDisplayUpdate;
        bool m_RequestGraphsUpdate;

        [SerializeField] SceneData m_SceneData;
        [SerializeField] List<ChannelStructsGroup> m_ChannelStructsGroups = new();
        [SerializeField] ChannelStruct[] m_ChannelStructs;

        public ChannelStruct[] ChannelStructs
        {
            get { return m_ChannelStructs; }
        }

        private const int CHANNEL_WARNING_THRESHOLD = 50;

        private WindowsReferencer m_WindowsReferencer = new();

        #endregion

        #region Public Methods

        public void OnExpandHandler()
        {
            m_OnExpand.Invoke();
        }

        public void OnMinimizeHandler()
        {
            m_OnMinimize.Invoke();
        }

        public async void ComputeAndDisplayGridGraphs()
        {
            var channelStructs = m_Scene.SelectedColumn.Sites.Where(s => s.State.IsFiltered && !s.State.IsMasked).Select(site => new ChannelStruct(site)).ToArray();
            if (channelStructs.Length > CHANNEL_WARNING_THRESHOLD)
            {
                int result = await DialogBoxManager.OpenAsync(Core.Enums.DialogBoxType.Warning, "High number of sites", string.Format("The number of sites you want to display is high ({0}): the recommended value is less than 50. This can cause performance issues. Do you really want to display that many sites?", channelStructs.Length), "Display", "Cancel");
                if (result == 0)
                {
                    GridInformations.Display(channelStructs);
                }
            }
            else
            {
                GridInformations.Display(channelStructs);
            }
        }

        public void ClearGrid()
        {
            GridInformations.Display(new ChannelStruct[0]);
        }

        public void DisplayChannelsGraphs(ChannelStruct[] channels)
        {
            m_ChannelStructs = channels;
            Display();
        }

        public void FilterChannels(ChannelStruct[] channels)
        {
            if (channels == null) throw new ArgumentNullException(nameof(channels));
            SiteFilterChannel[] requestedChannels = channels.Where(channel => channel != null && channel.Patient != null && !string.IsNullOrEmpty(channel.Channel)).Select(channel => new SiteFilterChannel(channel.Channel, channel.Patient.ID)).ToArray();
            SiteFilterRequest request = SiteFilterRequest.FromChannels(requestedChannels, externalLoadingIndicator: true);
            if (SiteFilterUiRequestRunner.TryRun(m_Scene, request, () => ApplyChannelFilterLocally(requestedChannels))) return;

            ApplyChannelFilterLocally(requestedChannels);
        }

        private void ApplyChannelFilterLocally(SiteFilterChannel[] channels)
        {
            var selected = channels.Select(channel => (channel.PatientId, channel.Channel)).ToHashSet();
            var assignments = m_Scene.Columns.SelectMany(column => column.Sites).Select(site => (site.State, selected.Contains((site.Information.PatientID, site.name))));
            m_Scene.ApplySiteStateBatch(() => SiteState.ApplyFilteredStateBatch(assignments));
            Module3DMain.OnRequestUpdateInSiteList.Invoke();
        }

        public void OpenGraphSettingsWindow()
        {
            var window = WindowsManager.Open("Graph settings window", null) as GraphSettingsWindow;
            window.ChannelStructsGroups = m_ChannelStructsGroups;
            window.OnDisplayChannelStructsGroupsGraphs.AddListener(groups =>
            {
                m_ChannelStructsGroups = groups;
                m_RequestSceneDataUpdate = true;
                m_RequestGraphsUpdate = true;
            });
            window.OnGenerateLocalizersGraphs.AddListener(curves =>
            {
                Presentation.SetLocalizers(curves);
                m_RequestGraphsUpdate = true;
            });
            m_WindowsReferencer.Add(window);
        }

        #endregion

        #region Private Methods

        private void Awake()
        {
            if (Presentation == null) SetBase3DScene();
            PersistentDataManager.UserPreferences.OnSavePreferences.AddListener(Display);
        }

        private void Update() => FlushPresentation();

        internal void FlushPresentation()
        {
            if (m_RequestSceneDataUpdate)
            {
                GenerateSceneData();
                m_RequestSceneDataUpdate = false;
            }

            if (m_RequestDisplayUpdate)
            {
                Display();
                m_RequestDisplayUpdate = false;
            }

            if (m_RequestGraphsUpdate)
            {
                DisplayGraphs();
                m_RequestGraphsUpdate = false;
            }
        }

        void OnValidate()
        {
            SetBase3DScene();
            if (m_ColorMap != null) SetColorMap();
            SetMinimized();
        }

        private void OnDestroy()
        {
            m_WindowsReferencer.CloseAll();
            Presentation?.Dispose();
            if (PersistentDataManager.IsInitialized) PersistentDataManager.UserPreferences.OnSavePreferences.RemoveListener(Display);
        }

        void GenerateSceneData()
        {
            if (!m_Scene.SceneInformation.CompletelyLoaded) return;
            List<Column> columns = new();
            m_ColumnDataBy3DColumn = new Dictionary<Column3D, Column>();
            foreach (var column in m_Scene.Columns)
            {
                if (!column.IsMinimized || PersistentDataManager.UserPreferences.Visualization.Graph.ShowCurvesOfMinimizedColumns)
                {
                    List<ChannelStructsGroup> groups = new();
                    if (m_Scene.ROIManager.SelectedROI != null)
                    {
                        IEnumerable<ChannelStruct> channels = column.Sites.Where(site => !site.State.IsOutOfROI && !site.State.IsMasked && !site.State.IsBlackListed).Select(site => new ChannelStruct(site));
                        if (channels.Count() > 0)
                            groups.Add(new ChannelStructsGroup(m_Scene.ROIManager.SelectedROI.Name, channels.ToList(), ChannelStructsGroup.GroupType.ROI));
                    }

                    groups.AddRange(m_ChannelStructsGroups);
                    if (column is Column3DIEEG ieegColumn)
                    {
                        IEEGData data = new(ieegColumn.ColumnIEEGData.Dataset, ieegColumn.ColumnIEEGData.DataName, ieegColumn.ColumnIEEGData.Bloc);
                        Column columnData = new(column.Name, data, groups);
                        m_ColumnDataBy3DColumn.Add(column, columnData);
                        columns.Add(columnData);
                    }
                    else if (column is Column3DCCEP ccepColumn && ccepColumn.IsSourceSiteSelected)
                    {
                        CCEPData data = new(ccepColumn.ColumnCCEPData.Dataset, ccepColumn.ColumnCCEPData.DataName, new ChannelStruct(ccepColumn.SelectedSourceSite), ccepColumn.ColumnCCEPData.Bloc);
                        Column columnData = new(column.Name, data, groups);
                        m_ColumnDataBy3DColumn.Add(column, columnData);
                        columns.Add(columnData);
                    }
                    else if (column is Column3DMEG megColumn)
                    {
                        MEGData data = new(megColumn.ColumnMEGData.Dataset, megColumn.SelectedMEGItem.Label, megColumn.SelectedMEGItem.Window);
                        Column columnData = new(column.Name, data, groups);
                        m_ColumnDataBy3DColumn.Add(column, columnData);
                        columns.Add(columnData);
                    }
                }
            }

            m_SceneData = new SceneData(columns);
            GridInformations.SetColumns(m_SceneData.Columns.ToArray());
        }

        void GenerateFilteredChannelStructs(string name, IEnumerable<Core.Object3D.Site> sites)
        {
            ChannelStructsGroup group = new(name, sites.Where(site => !site.State.IsMasked).Select(site => new ChannelStruct(site)), ChannelStructsGroup.GroupType.Custom);
            m_ChannelStructsGroups.RemoveAll(g => g.Name == name);
            m_ChannelStructsGroups.Add(group);
        }

        void Display()
        {
            if (Presentation == null || m_SceneData == null) return;
            Presentation.Rebuild(m_ChannelStructs, m_ChannelStructs.Length == 0 ? Array.Empty<Column>() : m_SceneData.Columns.ToArray());
            ChannelInformations.DisplayPresentation();
        }

        void DisplayGraphs()
        {
            if (Presentation == null || m_SceneData == null) return;
            Presentation.Rebuild(m_ChannelStructs, m_ChannelStructs.Length == 0 ? Array.Empty<Column>() : m_SceneData.Columns.ToArray(), rebuildMatrices: false);
            ChannelInformations.DisplayPresentation();
        }

        #endregion

        #region Handlers

        void OnSiteInformationRequestHandler(IEnumerable<Core.Object3D.Site> sites)
        {
            var channels = sites.Where(site => site == m_Scene.SelectedSite || !site.State.IsMasked).Select(site => new ChannelStruct(site)).ToArray();
            if (m_ChannelStructs.SequenceEqual(channels) && (m_RequestDisplayUpdate || Presentation.Channels.SequenceEqual(channels))) return;
            m_ChannelStructs = channels;
            m_RequestSceneDataUpdate = true;
            m_RequestDisplayUpdate = true;
        }

        void OnFilteredSitesRequestHandler(string name, IEnumerable<Core.Object3D.Site> sites)
        {
            GenerateFilteredChannelStructs(name, sites);
            m_RequestSceneDataUpdate = true;
            m_RequestGraphsUpdate = true;
        }

        void OnMinimizeColumnHandler()
        {
            m_RequestSceneDataUpdate = true;
            m_RequestDisplayUpdate = true;
        }

        void OnChangeSelectedColumn(Column3D column)
        {
            if (column is Column3DDynamic dynamicColumn && Scene.HasProjectedActivity)
            {
                if (column is Column3DCCEP ccepColumn && !ccepColumn.IsSourceSiteSelected) return;

                UpdateTime(dynamicColumn.Timeline.CurrentIndex, dynamicColumn);
            }
        }

        void OnChangeROIHandler()
        {
            m_RequestSceneDataUpdate = true;
            m_RequestGraphsUpdate = true;
        }

        void OnChangeColorMapHandler()
        {
            ColorMap = m_Scene.BrainColorMapTexture;
        }

        void OnChangeSourceHandler()
        {
            m_RequestSceneDataUpdate = true;
            m_RequestDisplayUpdate = true;
        }

        void OnSceneCompletelyLoaded()
        {
            if (m_Scene.SelectedSite) OnSiteInformationRequestHandler(m_Scene.GetSelectedSitesForInformation());
            m_RequestSceneDataUpdate = true;
        }

        void OnChangeSelectedMEGItem()
        {
            m_RequestSceneDataUpdate = true;
            m_RequestGraphsUpdate = true;
        }

        void OnChangeSiteState()
        {
            m_RequestSceneDataUpdate = true;
            m_RequestGraphsUpdate = true;
        }

        void OnUpdateGeneratorState(bool state)
        {
            ChannelInformations.UpdateTimeVisibility(state);
        }

        #endregion

        #region Setters

        void SetBase3DScene()
        {
            if (m_Scene != null)
            {
                if (!Application.isPlaying) return;
                Presentation?.Dispose();
                Presentation = new InformationPresentation(m_Scene, this);
                ChannelInformations.Bind(Presentation);
                m_ChannelStructs ??= Array.Empty<ChannelStruct>();
                m_Scene.OnRequestSiteInformation.AddListener(OnSiteInformationRequestHandler);
                m_Scene.OnRequestFilteredSitesGraph.AddListener(OnFilteredSitesRequestHandler);
                m_Scene.OnChangeColumnMinimizedState.AddListener(OnMinimizeColumnHandler);
                m_Scene.OnUpdateROI.AddListener(OnChangeROIHandler);
                m_Scene.OnChangeColormap.AddListener((t) => OnChangeColorMapHandler());
                m_Scene.OnSelectCCEPSource.AddListener(OnChangeSourceHandler);
                m_Scene.OnSceneCompletelyLoaded.AddListener(OnSceneCompletelyLoaded);
                m_Scene.OnUpdateGeneratorState.AddListener(OnUpdateGeneratorState);
                foreach (var column in m_Scene.Columns)
                {
                    column.OnSelect.AddListener(() => OnChangeSelectedColumn(column));
                    column.OnChangeSiteState.AddListener(s =>
                    {
                        if (s.State.CurrentChangeKind == SiteStateChangeKind.ScientificMask) OnChangeSiteState();
                    });
                }

                foreach (var column in m_Scene.ColumnsDynamic)
                {
                    if (column is Column3DCCEP ccepColumn)
                    {
                        ccepColumn.Timeline.OnUpdateCurrentIndex.AddListener(() =>
                        {
                            if (ccepColumn.IsSourceSiteSelected)
                            {
                                UpdateTime(ccepColumn.Timeline.CurrentIndex, ccepColumn);
                            }
                        });
                    }
                    else
                    {
                        column.Timeline.OnUpdateCurrentIndex.AddListener(() => UpdateTime(column.Timeline.CurrentIndex, column));
                    }
                }

                foreach (var column in m_Scene.ColumnsMEG)
                {
                    column.OnChangeSelectedMEG.AddListener(OnChangeSelectedMEGItem);
                }

                int maxNumberOfTrialMatrixColumn = Mathf.Max(Core.Data.Bloc.GetNumberOfColumns(m_Scene.ColumnsIEEG.Select(c => c.ColumnIEEGData.Bloc).Distinct()), Core.Data.Bloc.GetNumberOfColumns(m_Scene.ColumnsCCEP.Select(c => c.ColumnCCEPData.Bloc).Distinct()));
                ChannelInformations.SetMaxNumberOfTrialMatrixColumn(maxNumberOfTrialMatrixColumn);
                OnChangeColorMapHandler();

                SetColorMap();
                GenerateSceneData();
                if (m_Scene.SelectedSite) OnSiteInformationRequestHandler(m_Scene.GetSelectedSitesForInformation());
            }
        }

        void SetColorMap()
        {
            OnChangeColorMap.Invoke(m_ColorMap);
            Presentation?.Touch();
        }

        void SetMinimized()
        {
            m_OnChangeMinimized.Invoke(m_Minimized);
        }

        void UpdateTime(int index, Column3DDynamic column)
        {
            if (!m_Scene.SceneInformation.CompletelyLoaded) return;

            if (column.IsSelected && !column.IsMinimized)
            {
                Core.Data.SubBloc subBloc = null;
                foreach (var key in column.Timeline.SubTimelinesBySubBloc.Keys)
                {
                    if (column.Timeline.SubTimelinesBySubBloc[key] == column.Timeline.CurrentSubtimeline)
                    {
                        subBloc = key;
                        break;
                    }
                }

                float currentTime = column.Timeline.CurrentSubtimeline.GetLocalTime(index);
                if (m_ColumnDataBy3DColumn.TryGetValue(column, out Column columnData))
                {
                    ChannelInformations.UpdateTime(columnData, subBloc, currentTime);
                }
            }
        }

        #endregion
    }
}
