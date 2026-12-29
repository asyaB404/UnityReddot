#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 红点运行时可视化诊断窗口，用于追踪节点聚合、调用来源与 UI 对象绑定。
/// </summary>
public sealed class RedDotVisualizerWindow : EditorWindow
{
    private const double AutoRefreshInterval = 0.5d;
    private const float StatusWidth = 48f;
    private const float CountWidth = 46f;
    private const float BindingWidth = 52f;

    private static readonly Comparison<NodeView> NodeComparison = CompareNodeView;
    private static readonly Comparison<RedDotDebugWriteInfo> WriteComparison = CompareWriteInfo;

    private readonly List<UINotificationNode> _runtimeNodes = new List<UINotificationNode>();
    private readonly List<UINotificationOPRedDot> _runtimeOperations = new List<UINotificationOPRedDot>();
    private readonly List<RedDotDebugWriteInfo> _runtimeWrites = new List<RedDotDebugWriteInfo>();
    private readonly Dictionary<string, NodeView> _viewCache = new Dictionary<string, NodeView>();
    private readonly List<NodeView> _allViews = new List<NodeView>();
    private readonly List<NodeView> _filteredViews = new List<NodeView>();
    private readonly HashSet<string> _matchedPaths = new HashSet<string>();
    private readonly HashSet<string> _expandedPaths = new HashSet<string>();
    private readonly List<string> _expiredPaths = new List<string>();
    private readonly StringBuilder _textBuilder = new StringBuilder(512);

    private Vector2 _listScrollPosition;
    private Vector2 _detailScrollPosition;
    private string _searchText = string.Empty;
    private string _selectedPath = string.Empty;
    private bool _autoRefresh = true;
    private bool _onlyVisible = true;
    private bool _onlyDiagnostic;
    private double _nextRefreshTime;
    private int _refreshVersion;

    /// <summary>
    /// 打开红点可视化诊断窗口。
    /// </summary>
    /// <design>
    /// 窗口只在 PlayMode 读取 RedDotDataMgr 的编辑器快照，不修改业务红点状态。
    /// 刷新复杂度为 O(n log n)，n 为节点数；外部依赖为 RedDotDataMgr 与 UnityEditor。
    /// </design>
    [MenuItem("Tools/Red Dot/Visualizer")]
    public static void ShowWindow()
    {
        RedDotVisualizerWindow window = GetWindow<RedDotVisualizerWindow>("红点可视化");
        window.minSize = new Vector2(860f, 520f);
        window.Show();
    }

    private void OnEnable()
    {
        _nextRefreshTime = 0d;
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
    }

    private void OnDisable()
    {
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
    }

    private void OnInspectorUpdate()
    {
        if (!_autoRefresh || !Application.isPlaying || EditorApplication.timeSinceStartup < _nextRefreshTime)
        {
            return;
        }

        RefreshData();
        Repaint();
    }

    private void OnGUI()
    {
        DrawToolbar();

        if (!Application.isPlaying)
        {
            EditorGUILayout.HelpBox("请先进入 PlayMode。工具会展示当前运行会话中的红点路径、贡献来源、聚合关系和绑定对象。", MessageType.Info);
            return;
        }

        DrawSummary();
        DrawNodeTable();
        DrawSelectedDetail();
    }

    private void DrawToolbar()
    {
        EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
        GUILayout.Label("搜索", GUILayout.Width(32f));
        string searchText = EditorGUILayout.TextField(_searchText, GUILayout.MinWidth(140f));
        if (!string.Equals(searchText, _searchText, StringComparison.Ordinal))
        {
            _searchText = searchText;
            RebuildFilteredViews();
        }

        bool onlyVisible = GUILayout.Toggle(_onlyVisible, "仅显示红点", EditorStyles.toolbarButton, GUILayout.Width(88f));
        if (onlyVisible != _onlyVisible)
        {
            _onlyVisible = onlyVisible;
            RebuildFilteredViews();
        }

        bool onlyDiagnostic = GUILayout.Toggle(_onlyDiagnostic, "仅诊断提示", EditorStyles.toolbarButton, GUILayout.Width(88f));
        if (onlyDiagnostic != _onlyDiagnostic)
        {
            _onlyDiagnostic = onlyDiagnostic;
            RebuildFilteredViews();
        }

        _autoRefresh = GUILayout.Toggle(_autoRefresh, "自动刷新", EditorStyles.toolbarButton, GUILayout.Width(72f));
        if (GUILayout.Button("立即刷新", EditorStyles.toolbarButton, GUILayout.Width(72f)))
        {
            RefreshData();
        }

        GUI.enabled = Application.isPlaying;
        if (GUILayout.Button("清空来源历史", EditorStyles.toolbarButton, GUILayout.Width(92f)) &&
            EditorUtility.DisplayDialog("清空红点来源历史", "只清除诊断来源记录，不改变红点计数和显示状态。", "清空", "取消"))
        {
            RedDotDataMgr.Inst.DebugClearWriteHistory();
            RefreshData();
        }
        GUI.enabled = true;
        EditorGUILayout.EndHorizontal();
    }

    private void DrawSummary()
    {
        int visibleCount = 0;
        int diagnosticCount = 0;
        for (int i = 0; i < _allViews.Count; i++)
        {
            NodeView view = _allViews[i];
            if (view.Visible)
            {
                visibleCount++;
            }
            if (!string.IsNullOrEmpty(view.GetDiagnostic()))
            {
                diagnosticCount++;
            }
        }

        EditorGUILayout.LabelField(
            "节点 " + _allViews.Count + "    显示 " + visibleCount + "    诊断提示 " + diagnosticCount + "    当前列表 " + _filteredViews.Count,
            EditorStyles.helpBox);
    }

    private void DrawNodeTable()
    {
        EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
        GUILayout.Label("状态", GUILayout.Width(StatusWidth));
        GUILayout.Label("节点（点击父节点展开/收起）", GUILayout.MinWidth(260f));
        GUILayout.Label("总数", GUILayout.Width(CountWidth));
        GUILayout.Label("自身", GUILayout.Width(CountWidth));
        GUILayout.Label("子级", GUILayout.Width(CountWidth));
        GUILayout.Label("调用者", GUILayout.Width(220f));
        GUILayout.Label("绑定", GUILayout.Width(BindingWidth));
        GUILayout.Label("诊断", GUILayout.Width(190f));
        EditorGUILayout.EndHorizontal();

        float listHeight = Mathf.Max(210f, position.height * 0.45f);
        _listScrollPosition = EditorGUILayout.BeginScrollView(_listScrollPosition, GUILayout.Height(listHeight));
        bool hierarchyChanged = false;
        for (int i = 0; i < _filteredViews.Count; i++)
        {
            hierarchyChanged |= DrawNodeRow(_filteredViews[i]);
        }
        EditorGUILayout.EndScrollView();
        if (hierarchyChanged)
        {
            RebuildFilteredViews();
            Repaint();
        }
    }

    private bool DrawNodeRow(NodeView view)
    {
        bool selected = string.Equals(_selectedPath, view.Path, StringComparison.Ordinal);
        bool hierarchyChanged = false;
        Color oldBackgroundColor = GUI.backgroundColor;
        if (selected)
        {
            GUI.backgroundColor = new Color(0.45f, 0.75f, 1f);
        }
        else if (view.Visible)
        {
            GUI.backgroundColor = new Color(1f, 0.55f, 0.55f);
        }

        EditorGUILayout.BeginHorizontal();
        GUILayout.Label(view.Visible ? "显示" : "隐藏", EditorStyles.miniLabel, GUILayout.Width(StatusWidth));
        GUILayout.Space(view.Depth * 12f);
        string foldoutMark = view.HasFilteredChildren ? (_expandedPaths.Contains(view.Path) ? "▼ " : "▶ ") : "  ";
        GUIContent nodeContent = new GUIContent(foldoutMark + view.DisplayName, view.Path);
        if (GUILayout.Button(nodeContent, EditorStyles.miniButton, GUILayout.MinWidth(Mathf.Max(80f, 260f - view.Depth * 12f))))
        {
            _selectedPath = view.Path;
            if (view.HasFilteredChildren)
            {
                if (!_expandedPaths.Add(view.Path))
                {
                    _expandedPaths.Remove(view.Path);
                }
                hierarchyChanged = true;
            }
        }
        GUILayout.Label(view.TotalCount.ToString(), GUILayout.Width(CountWidth));
        GUILayout.Label(view.SelfCount.ToString(), GUILayout.Width(CountWidth));
        GUILayout.Label(view.ChildCount.ToString(), GUILayout.Width(CountWidth));
        GUILayout.Label(view.CallerSummary, EditorStyles.miniLabel, GUILayout.Width(220f));
        GUILayout.Label(view.Bindings.Count.ToString(), GUILayout.Width(BindingWidth));
        GUILayout.Label(view.GetDiagnostic(), EditorStyles.miniLabel, GUILayout.Width(190f));
        EditorGUILayout.EndHorizontal();
        GUI.backgroundColor = oldBackgroundColor;
        return hierarchyChanged;
    }

    private void DrawSelectedDetail()
    {
        NodeView view;
        if (string.IsNullOrEmpty(_selectedPath) || !_viewCache.TryGetValue(_selectedPath, out view) || view.Version != _refreshVersion)
        {
            EditorGUILayout.HelpBox("选择一个节点查看当前贡献者、最近写入源码和 UI 绑定对象。", MessageType.None);
            return;
        }

        EditorGUILayout.Space(4f);
        EditorGUILayout.LabelField("节点详情", EditorStyles.boldLabel);
        _detailScrollPosition = EditorGUILayout.BeginScrollView(_detailScrollPosition);
        EditorGUILayout.SelectableLabel(view.Path, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
        EditorGUILayout.LabelField("状态", view.Visible ? "显示" : "隐藏");
        EditorGUILayout.LabelField("计数", "总数 " + view.TotalCount + " / 自身 " + view.SelfCount + " / 子级 " + view.ChildCount);
        EditorGUILayout.LabelField("父级策略", view.NotifyParent.ToString());
        EditorGUILayout.LabelField("显示控制", view.AlwaysHide ? "强制隐藏" : (view.IsErased ? "已擦除，等待下一次 Set(true)" : "正常"));
        EditorGUILayout.LabelField("诊断", view.GetDiagnostic());
        EditorGUILayout.LabelField("当前调用者", string.IsNullOrEmpty(view.CallerSummary) ? "无" : view.CallerSummary);

        EditorGUILayout.Space(4f);
        EditorGUILayout.LabelField("最近写入来源", EditorStyles.boldLabel);
        if (view.Writes.Count == 0)
        {
            EditorGUILayout.LabelField("无记录（仅记录本次 PlayMode 中通过 Set 写入的来源）", EditorStyles.miniLabel);
        }
        else
        {
            for (int i = 0; i < view.Writes.Count; i++)
            {
                DrawWriteInfo(view, view.Writes[i]);
            }
        }

        EditorGUILayout.Space(4f);
        EditorGUILayout.LabelField("绑定对象", EditorStyles.boldLabel);
        if (view.Bindings.Count == 0)
        {
            EditorGUILayout.LabelField("当前没有 UI 对象绑定该路径", EditorStyles.miniLabel);
        }
        else
        {
            for (int i = 0; i < view.Bindings.Count; i++)
            {
                DrawBinding(view.Bindings[i]);
            }
        }

        if (GUILayout.Button("复制该节点诊断信息", GUILayout.Width(160f)))
        {
            CopyDiagnostic(view);
        }
        EditorGUILayout.EndScrollView();
    }

    private void DrawWriteInfo(NodeView view, RedDotDebugWriteInfo writeInfo)
    {
        bool activeContribution = writeInfo.Visible && view.ActiveCallers.Contains(writeInfo.Caller);
        EditorGUILayout.BeginHorizontal();
        GUILayout.Label(activeContribution ? "生效" : "未生效", GUILayout.Width(48f));
        GUILayout.Label(writeInfo.Caller, GUILayout.Width(180f));
        GUILayout.Label(writeInfo.Visible ? "Set(true)" : "Set(false)", GUILayout.Width(66f));
        string sourceLabel = string.IsNullOrEmpty(writeInfo.FilePath)
            ? "未知来源"
            : Path.GetFileName(writeInfo.FilePath) + ":" + writeInfo.LineNumber + "  " + writeInfo.MemberName;
        GUI.enabled = !string.IsNullOrEmpty(writeInfo.FilePath);
        if (GUILayout.Button(sourceLabel, EditorStyles.linkLabel))
        {
            OpenSource(writeInfo);
        }
        GUI.enabled = true;
        EditorGUILayout.EndHorizontal();
    }

    private static void DrawBinding(GameObject target)
    {
        EditorGUILayout.BeginHorizontal();
        if (target == null)
        {
            GUILayout.Label("Missing GameObject", EditorStyles.miniLabel);
        }
        else
        {
            GUILayout.Label(target.activeSelf ? "activeSelf=true" : "activeSelf=false", GUILayout.Width(112f));
            GUILayout.Label(target.activeInHierarchy ? "层级可见" : "层级隐藏", GUILayout.Width(70f));
            if (GUILayout.Button(target.name, EditorStyles.linkLabel))
            {
                Selection.activeGameObject = target;
                EditorGUIUtility.PingObject(target);
            }
        }
        EditorGUILayout.EndHorizontal();
    }

    /// <design>
    /// 复用节点视图缓存和临时集合，自动刷新仅更新字段；排序为 O(n log n)，绑定与来源归并为 O(n)。
    /// 边界风险：仅允许 PlayMode 调用，避免在编辑态访问容器单例并产生无效运行时实例。
    /// </design>
    private void RefreshData()
    {
        _nextRefreshTime = EditorApplication.timeSinceStartup + AutoRefreshInterval;
        if (!Application.isPlaying)
        {
            ClearCurrentViews();
            return;
        }

        _refreshVersion++;
        _allViews.Clear();
        RedDotDataMgr manager = RedDotDataMgr.Inst;
        manager.DebugCollectNodes(_runtimeNodes);
        manager.DebugCollectRegisteredObjects(_runtimeOperations);
        manager.DebugCollectWrites(_runtimeWrites);

        for (int i = 0; i < _runtimeNodes.Count; i++)
        {
            UINotificationNode node = _runtimeNodes[i];
            NodeView view = TouchView(node.Path);
            view.NodeExists = true;
            view.Visible = node.IsRedDotVisible;
            view.TotalCount = node.NotificationCount;
            view.SelfCount = node.DebugSelfNotificationCount;
            view.ChildCount = node.DebugChildNotificationCount;
            view.NotifyParent = node.NotifyParent;
            view.AlwaysHide = node.DebugAlwaysHide;
            view.IsErased = node.DebugCurrentSerialNum >= node.DebugDisplaySerialNum && node.NotificationCount > 0;
            HashSet<string> callers = node.DebugGetCallerNames();
            if (callers != null)
            {
                foreach (string caller in callers)
                {
                    view.ActiveCallers.Add(caller);
                }
            }
            view.RebuildCallerSummary(_textBuilder);
        }

        for (int i = 0; i < _runtimeOperations.Count; i++)
        {
            UINotificationOPRedDot operation = _runtimeOperations[i];
            string path = operation != null ? operation.path : string.Empty;
            if (!string.IsNullOrEmpty(path))
            {
                TouchView(path).Bindings.Add(operation.gameObject);
            }
        }

        for (int i = 0; i < _runtimeWrites.Count; i++)
        {
            RedDotDebugWriteInfo writeInfo = _runtimeWrites[i];
            if (writeInfo != null && !string.IsNullOrEmpty(writeInfo.Path))
            {
                TouchView(writeInfo.Path).Writes.Add(writeInfo);
            }
        }

        for (int i = 0; i < _allViews.Count; i++)
        {
            _allViews[i].Writes.Sort(WriteComparison);
        }
        _allViews.Sort(NodeComparison);
        RemoveExpiredViews();
        RebuildFilteredViews();
    }

    private NodeView TouchView(string path)
    {
        NodeView view;
        if (!_viewCache.TryGetValue(path, out view))
        {
            view = new NodeView(path);
            _viewCache.Add(path, view);
        }
        if (view.Version != _refreshVersion)
        {
            view.Reset(_refreshVersion);
            _allViews.Add(view);
        }
        return view;
    }

    private void RemoveExpiredViews()
    {
        _expiredPaths.Clear();
        foreach (KeyValuePair<string, NodeView> pair in _viewCache)
        {
            if (pair.Value.Version != _refreshVersion)
            {
                _expiredPaths.Add(pair.Key);
            }
        }
        for (int i = 0; i < _expiredPaths.Count; i++)
        {
            string expiredPath = _expiredPaths[i];
            _viewCache.Remove(expiredPath);
            _expandedPaths.Remove(expiredPath);
        }
    }

    /// <design>
    /// 先筛选候选节点，再沿路径查找最近的候选父节点建立折叠关系；根节点默认收起，用户展开状态跨自动刷新保留。
    /// 时间复杂度为 O(n * d)，n 为节点数、d 为最大路径深度；不创建临时集合，避免自动刷新产生额外 GC。
    /// 边界风险：筛选条件排除中间节点时，后代会挂到最近的匹配祖先下；外部依赖仅为当前运行时节点快照。
    /// </design>
    private void RebuildFilteredViews()
    {
        _filteredViews.Clear();
        _matchedPaths.Clear();
        for (int i = 0; i < _allViews.Count; i++)
        {
            NodeView view = _allViews[i];
            view.HasFilteredChildren = false;
            if (_onlyVisible && !view.Visible)
            {
                continue;
            }
            if (_onlyDiagnostic && string.IsNullOrEmpty(view.GetDiagnostic()))
            {
                continue;
            }
            if (!string.IsNullOrEmpty(_searchText) &&
                view.Path.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) < 0 &&
                view.CallerSummary.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }
            _matchedPaths.Add(view.Path);
        }

        for (int i = 0; i < _allViews.Count; i++)
        {
            NodeView view = _allViews[i];
            if (!_matchedPaths.Contains(view.Path))
            {
                continue;
            }

            bool hiddenByCollapsedAncestor = false;
            bool foundNearestMatchedAncestor = false;
            string parentPath = view.ParentPath;
            while (!string.IsNullOrEmpty(parentPath))
            {
                if (_matchedPaths.Contains(parentPath))
                {
                    NodeView parentView;
                    if (!foundNearestMatchedAncestor && _viewCache.TryGetValue(parentPath, out parentView))
                    {
                        parentView.HasFilteredChildren = true;
                        foundNearestMatchedAncestor = true;
                    }
                    if (!_expandedPaths.Contains(parentPath))
                    {
                        hiddenByCollapsedAncestor = true;
                    }
                }
                parentPath = GetParentPath(parentPath);
            }

            if (!hiddenByCollapsedAncestor)
            {
                _filteredViews.Add(view);
            }
        }
    }

    private static string GetParentPath(string path)
    {
        int separatorIndex = path.LastIndexOf('/');
        return separatorIndex > 0 ? path.Substring(0, separatorIndex) : string.Empty;
    }

    private void CopyDiagnostic(NodeView view)
    {
        _textBuilder.Length = 0;
        _textBuilder.Append("Path: ").AppendLine(view.Path);
        _textBuilder.Append("Visible: ").AppendLine(view.Visible.ToString());
        _textBuilder.Append("Count: total=").Append(view.TotalCount).Append(", self=").Append(view.SelfCount)
            .Append(", child=").AppendLine(view.ChildCount.ToString());
        _textBuilder.Append("Callers: ").AppendLine(string.IsNullOrEmpty(view.CallerSummary) ? "无" : view.CallerSummary);
        _textBuilder.Append("Diagnostic: ").AppendLine(view.GetDiagnostic());
        for (int i = 0; i < view.Writes.Count; i++)
        {
            RedDotDebugWriteInfo write = view.Writes[i];
            _textBuilder.Append("Write: ").Append(write.Visible ? "true" : "false").Append(" | ").Append(write.Caller)
                .Append(" | ").Append(write.FilePath).Append(':').Append(write.LineNumber).Append(" | ").AppendLine(write.MemberName);
        }
        for (int i = 0; i < view.Bindings.Count; i++)
        {
            GameObject target = view.Bindings[i];
            _textBuilder.Append("Binding: ").AppendLine(target == null ? "Missing GameObject" : GetHierarchyPath(target.transform));
        }
        EditorGUIUtility.systemCopyBuffer = _textBuilder.ToString();
        ShowNotification(new GUIContent("诊断信息已复制"));
    }

    private void ClearCurrentViews()
    {
        _runtimeNodes.Clear();
        _runtimeOperations.Clear();
        _runtimeWrites.Clear();
        _viewCache.Clear();
        _allViews.Clear();
        _filteredViews.Clear();
        _matchedPaths.Clear();
        _expandedPaths.Clear();
        _selectedPath = string.Empty;
    }

    private void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.EnteredEditMode)
        {
            ClearCurrentViews();
            Repaint();
        }
        else if (state == PlayModeStateChange.EnteredPlayMode)
        {
            RefreshData();
            Repaint();
        }
    }

    private void OpenSource(RedDotDebugWriteInfo writeInfo)
    {
        string assetPath = ToAssetPath(writeInfo.FilePath);
        MonoScript script = AssetDatabase.LoadAssetAtPath<MonoScript>(assetPath);
        if (script != null)
        {
            AssetDatabase.OpenAsset(script, writeInfo.LineNumber);
        }
        else
        {
            ShowNotification(new GUIContent("无法定位源码：" + assetPath));
        }
    }

    private static string ToAssetPath(string filePath)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return string.Empty;
        }
        string normalizedPath = filePath.Replace('\\', '/');
        int assetsIndex = normalizedPath.IndexOf("Assets/", StringComparison.OrdinalIgnoreCase);
        return assetsIndex >= 0 ? normalizedPath.Substring(assetsIndex) : normalizedPath;
    }

    private static string GetHierarchyPath(Transform target)
    {
        if (target == null)
        {
            return "Missing Transform";
        }
        StringBuilder builder = new StringBuilder(target.name);
        Transform parent = target.parent;
        while (parent != null)
        {
            builder.Insert(0, '/').Insert(0, parent.name);
            parent = parent.parent;
        }
        return builder.ToString();
    }

    private static int CompareNodeView(NodeView left, NodeView right)
    {
        return string.Compare(left.Path, right.Path, StringComparison.Ordinal);
    }

    private static int CompareWriteInfo(RedDotDebugWriteInfo left, RedDotDebugWriteInfo right)
    {
        return right.Sequence.CompareTo(left.Sequence);
    }

    private sealed class NodeView
    {
        public readonly string Path;
        public readonly string ParentPath;
        public readonly string DisplayName;
        public readonly int Depth;
        public readonly List<GameObject> Bindings = new List<GameObject>();
        public readonly List<RedDotDebugWriteInfo> Writes = new List<RedDotDebugWriteInfo>();
        public readonly HashSet<string> ActiveCallers = new HashSet<string>();
        public int Version;
        public bool NodeExists;
        public bool Visible;
        public int TotalCount;
        public int SelfCount;
        public int ChildCount;
        public int NotifyParent;
        public bool AlwaysHide;
        public bool IsErased;
        public bool HasFilteredChildren;
        public string CallerSummary = string.Empty;

        public NodeView(string path)
        {
            Path = path;
            int separatorIndex = path.LastIndexOf('/');
            ParentPath = separatorIndex > 0 ? path.Substring(0, separatorIndex) : string.Empty;
            DisplayName = separatorIndex >= 0 && separatorIndex < path.Length - 1 ? path.Substring(separatorIndex + 1) : path;
            for (int i = 0; i < path.Length; i++)
            {
                if (path[i] == '/')
                {
                    Depth++;
                }
            }
        }

        public void Reset(int version)
        {
            Version = version;
            NodeExists = false;
            Visible = false;
            TotalCount = 0;
            SelfCount = 0;
            ChildCount = 0;
            NotifyParent = 0;
            AlwaysHide = false;
            IsErased = false;
            HasFilteredChildren = false;
            CallerSummary = string.Empty;
            Bindings.Clear();
            Writes.Clear();
            ActiveCallers.Clear();
        }

        public void RebuildCallerSummary(StringBuilder builder)
        {
            builder.Length = 0;
            foreach (string caller in ActiveCallers)
            {
                if (builder.Length > 0)
                {
                    builder.Append(", ");
                }
                builder.Append(caller);
            }
            CallerSummary = builder.ToString();
        }

        public string GetDiagnostic()
        {
            if (!NodeExists)
            {
                return "节点未创建，仅有历史或绑定";
            }
            for (int i = 0; i < Bindings.Count; i++)
            {
                GameObject target = Bindings[i];
                if (target == null)
                {
                    return "存在丢失的绑定对象";
                }
                if (target.activeSelf != Visible)
                {
                    return "绑定对象显隐与节点不一致";
                }
            }
            if (TotalCount > 0 && !Visible)
            {
                return AlwaysHide ? "有计数但被强制隐藏" : "有计数但已被擦除";
            }
            if (Visible && Bindings.Count == 0)
            {
                return "显示中但当前无绑定对象";
            }
            if (SelfCount == 0 && ChildCount > 0)
            {
                return "由子节点聚合显示";
            }
            return string.Empty;
        }
    }
}

#endif
