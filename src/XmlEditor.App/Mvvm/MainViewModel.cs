using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using XmlEditor.App.Services;
using XmlEditor.App.Themes;
using XmlEditor.Core.Editing;
using XmlEditor.Core.Export;
using XmlEditor.Core.Filtering;
using XmlEditor.Core.Model;
using XmlEditor.Core.Parsing;
using XmlEditor.Core.Persistence;
using XmlEditor.Core.Statistics;

namespace XmlEditor.App.Mvvm;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly XmlIndexBuilder _indexBuilder = new();
    private readonly XmlPersistenceService _persistence = new();
    private readonly StatisticsService _statisticsService = new();
    private readonly TabularExportService _exportService = new();
    private readonly JsonExportService _jsonExportService = new();
    private readonly EditCommandManager _commands = new();

    private XmlIndex? _index;
    private FilterEngine? _filterEngine;
    private CancellationTokenSource? _loadCts;

    public MainViewModel()
    {
        Statistics = new StatisticsViewModel();
        Roots = new ObservableCollection<TreeNodeViewModel>();
        AttributeRows = new ObservableCollection<AttributeRowViewModel>();
        // App.xaml.cs already loaded and applied the persisted theme before
        // the window opened. Sync the toggle's bound flag so it shows the
        // correct checked state without firing a redundant Apply.
        _isDarkTheme = ThemeManager.Current == ThemeManager.Mode.Dark;
        _commands.Changed += () =>
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(WindowTitle));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
        };
    }

    public ObservableCollection<TreeNodeViewModel> Roots { get; }
    public ObservableCollection<AttributeRowViewModel> AttributeRows { get; }
    public StatisticsViewModel Statistics { get; }

    [ObservableProperty] private string? _filePath;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private double _loadProgress;
    [ObservableProperty] private string _status = "Готово";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _searchStatus = "";
    [ObservableProperty] private string _filterExpression = "";
    [ObservableProperty] private string? _filterError;
    [ObservableProperty] private int _filterMatchCount;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveFilteredAsCommand))]
    private bool _filterActive;
    [ObservableProperty] private TreeNodeViewModel? _selectedNode;
    [ObservableProperty] private string? _selectedNodeText;
    [ObservableProperty] private string? _selectedNodeName;
    [ObservableProperty] private bool _isSplitView;
    [ObservableProperty] private bool _isDarkTheme;

    partial void OnIsDarkThemeChanged(bool value) =>
        ThemeManager.Apply(value ? ThemeManager.Mode.Dark : ThemeManager.Mode.Light);
    /// <summary>Width of the value column shared by the column header strip
    /// and every tree row. Updated by the draggable splitter so all rows
    /// resize in lock-step.</summary>
    [ObservableProperty] private double _valueColumnWidth = 280;

    public string ViewModeLabel => IsSplitView ? "Структура XML — теги и значения" : "Структура XML";

    partial void OnIsSplitViewChanged(bool value) => OnPropertyChanged(nameof(ViewModeLabel));

    private List<XmlNodeRecord>? _searchSnapshot;
    private string _searchSnapshotKey = "";
    private int _searchCursor = -1;
    private FilterContext? _currentFilter;

    public event System.Action? FocusRequested;

    public bool IsDirty => _commands.IsDirty;
    public bool HasFile => _index is not null;
    public string WindowTitle =>
        (_index is null ? "XML Editor" : $"XML Editor — {Path.GetFileName(FilePath)}{(IsDirty ? " *" : "")}");

    private bool _suppressInspectorBinding;

    partial void OnSelectedNodeChanged(TreeNodeViewModel? value)
    {
        _suppressInspectorBinding = true;
        AttributeRows.Clear();

        // Attribute rows are virtual children; populate the inspector from the
        // owning element instead so attribute editing keeps working.
        var inspected = value?.IsAttribute == true ? value.Parent?.Node : value?.Node;
        if (inspected is null)
        {
            SelectedNodeText = null;
            SelectedNodeName = null;
        }
        else
        {
            SelectedNodeText = inspected.InlineText;
            SelectedNodeName = inspected.LocalName;
            foreach (var a in inspected.Attributes)
                AttributeRows.Add(new AttributeRowViewModel(inspected, a, _commands));
        }
        _suppressInspectorBinding = false;

        AddChildCommand.NotifyCanExecuteChanged();
        RemoveNodeCommand.NotifyCanExecuteChanged();
        ApplyTextEditCommand.NotifyCanExecuteChanged();
        ApplyRenameCommand.NotifyCanExecuteChanged();
        CopyTagCommand.NotifyCanExecuteChanged();
        CopyValueCommand.NotifyCanExecuteChanged();
        ExpandSubtreeCommand.NotifyCanExecuteChanged();
        FindSameNextCommand.NotifyCanExecuteChanged();
        ExportSelectedNodeToExcelCommand.NotifyCanExecuteChanged();
        ExportSelectedNodeToJsonCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedNodeTextChanged(string? value)
    {
        if (_suppressInspectorBinding) return;
        if (SelectedNode?.Node is null) return;
        var current = SelectedNode.Node.InlineText;
        if (string.Equals(current, value, StringComparison.Ordinal)) return;
        _commands.Execute(new SetTextCommand(SelectedNode.Node, value));
        SelectedNode.RefreshHeader();
    }

    partial void OnSelectedNodeNameChanged(string? value)
    {
        if (_suppressInspectorBinding) return;
        if (SelectedNode?.Node is null || string.IsNullOrWhiteSpace(value)) return;
        if (string.Equals(SelectedNode.Node.LocalName, value, StringComparison.Ordinal)) return;
        _commands.Execute(new RenameNodeCommand(SelectedNode.Node, value));
        SelectedNode.RefreshHeader();
    }

    partial void OnSearchTextChanged(string value)
    {
        // Reset cursor; jump to first match (incrementally) on change.
        _searchCursor = -1;
        if (string.IsNullOrEmpty(value))
        {
            SearchStatus = "";
            return;
        }
        DoFind(+1, fromTop: true);
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "XML files (*.xml)|*.xml|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true) return;
        await LoadAsync(dlg.FileName);
    }

    [RelayCommand]
    private void RegisterAsDefaultXmlViewer()
    {
        try
        {
            FileAssociation.Register();
            Status = "Зарегистрировано. Откроется окно настроек Windows.";
            var result = MessageBox.Show(
                "Приложение зарегистрировано как обработчик XML.\n\n" +
                "Чтобы Windows открывал .xml именно в нём по двойному клику, " +
                "нужно один раз выбрать его в системных настройках.\n\n" +
                "Открыть «Приложения по умолчанию» сейчас?",
                "Сделать просмотрщиком XML",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (result == MessageBoxResult.Yes)
                FileAssociation.OpenDefaultAppsSettings();
        }
        catch (Exception ex)
        {
            Status = $"Ошибка регистрации: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка регистрации", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public async Task LoadAsync(string path)
    {
        try
        {
            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            IsLoading = true;
            LoadProgress = 0;
            Status = $"Загружаем {Path.GetFileName(path)}…";
            FilePath = path;

            var progress = new Progress<double>(p => LoadProgress = p);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var index = await Task.Run(() => _indexBuilder.BuildAsync(path, progress, _loadCts.Token), _loadCts.Token);
            sw.Stop();

            _index = index;
            _filterEngine = new FilterEngine(index);
            _commands.Clear();
            FilterActive = false;
            FilterMatchCount = 0;
            _searchSnapshot = null;
            _searchCursor = -1;

            BuildRootsWithFilter(null);

            Status = $"Готово — {index.Count:N0} узлов за {sw.ElapsedMilliseconds} мс";
            OnPropertyChanged(nameof(HasFile));
            OnPropertyChanged(nameof(WindowTitle));
            SaveCommand.NotifyCanExecuteChanged();
            SaveAsCommand.NotifyCanExecuteChanged();
            ComputeStatisticsCommand.NotifyCanExecuteChanged();
            ExportToExcelCommand.NotifyCanExecuteChanged();
            ExportToJsonCommand.NotifyCanExecuteChanged();
        }
        catch (OperationCanceledException)
        {
            Status = "Загрузка отменена";
        }
        catch (Exception ex)
        {
            Status = $"Ошибка: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка загрузки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private async Task SaveAsync()
    {
        if (_index is null || FilePath is null) return;
        try
        {
            Status = "Сохранение…";
            await _persistence.SaveAsync(_index, FilePath);
            _commands.MarkSaved();
            Status = "Сохранено";
            OnPropertyChanged(nameof(WindowTitle));
        }
        catch (Exception ex)
        {
            Status = $"Ошибка сохранения: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка сохранения", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private async Task SaveAsAsync()
    {
        if (_index is null) return;
        var dlg = new SaveFileDialog
        {
            Filter = "XML files (*.xml)|*.xml|All files (*.*)|*.*",
            FileName = Path.GetFileName(FilePath ?? "document.xml"),
        };
        if (dlg.ShowDialog() != true) return;
        FilePath = dlg.FileName;
        await SaveAsync();
    }

    [RelayCommand(CanExecute = nameof(CanSaveFiltered))]
    private async Task SaveFilteredAsAsync()
    {
        if (_index is null || _currentFilter is null) return;
        var baseName = Path.GetFileNameWithoutExtension(FilePath ?? "document");
        var dlg = new SaveFileDialog
        {
            Filter = "XML files (*.xml)|*.xml|All files (*.*)|*.*",
            FileName = baseName + ".filtered.xml",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            Status = "Сохранение отфильтрованного…";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = _index;
            var filterCtx = _currentFilter;
            var filtered = await Task.Run(() => BuildFilteredIndex(snapshot, filterCtx));
            await _persistence.SaveAsync(filtered, dlg.FileName);
            sw.Stop();
            Status = $"Отфильтрованное сохранено: {filtered.Count:N0} узлов в {Path.GetFileName(dlg.FileName)} за {sw.ElapsedMilliseconds} мс";
        }
        catch (Exception ex)
        {
            Status = $"Ошибка сохранения: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка сохранения отфильтрованного", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool CanSaveFiltered() => _index is not null && _currentFilter is not null && FilterActive;

    /// <summary>
    /// Builds a new index containing only nodes that passed the current filter.
    /// Visible-set construction guarantees ancestors of every match are
    /// included, so the result is always a connected, well-formed XML tree.
    /// </summary>
    private static XmlIndex BuildFilteredIndex(XmlIndex source, FilterContext ctx)
    {
        var dst = new XmlIndex { FilePath = source.FilePath, FileSize = 0 };
        if (source.RootId is not long rootId) return dst;
        if (!ctx.IsVisible(rootId))
        {
            // Root not visible — nothing to save (no matches).
            return dst;
        }
        CopyVisibleSubtree(source, dst, rootId, parentId: null, ctx);
        return dst;
    }

    private static void CopyVisibleSubtree(XmlIndex src, XmlIndex dst, long srcId, long? parentId, FilterContext ctx)
    {
        if (!ctx.IsVisible(srcId)) return;
        var srcNode = src.TryGet(srcId);
        if (srcNode is null) return;

        var depth = parentId is null ? 0 : (dst.TryGet(parentId.Value)!.Depth + 1);
        var copy = new XmlNodeRecord
        {
            Id = dst.AllocateId(),
            ParentId = parentId,
            Depth = depth,
            LocalName = srcNode.LocalName,
            Prefix = srcNode.Prefix,
            NamespaceUri = srcNode.NamespaceUri,
            StartOffset = -1,
            IsEmpty = srcNode.IsEmpty,
            InlineText = srcNode.InlineText,
            TextTruncated = srcNode.TextTruncated,
        };
        foreach (var a in srcNode.Attributes) copy.Attributes.Add(a.Clone());
        dst.AddNode(copy);

        foreach (var childId in src.GetChildIds(srcId))
            CopyVisibleSubtree(src, dst, childId, copy.Id, ctx);
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() { _commands.Undo(); RefreshSelected(); }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() { _commands.Redo(); RefreshSelected(); }

    private bool CanUndo() => _commands.CanUndo;
    private bool CanRedo() => _commands.CanRedo;

    [RelayCommand(CanExecute = nameof(HasElementSelection))]
    private void AddChild()
    {
        if (_index is null || SelectedNode?.Node is null || SelectedNode.IsAttribute) return;
        var name = "newElement";
        var cmd = new AddChildNodeCommand(_index, SelectedNode.Node, name);
        _commands.Execute(cmd);
        SelectedNode.EnsureChildrenLoaded();
        SelectedNode.ReloadChildren();
        SelectedNode.IsExpanded = true;
    }

    [RelayCommand(CanExecute = nameof(HasElementSelection))]
    private void RemoveNode()
    {
        if (_index is null || SelectedNode?.Node is null || SelectedNode.IsAttribute) return;
        var parent = SelectedNode.Parent;
        var cmd = new RemoveNodeCommand(_index, SelectedNode.Node);
        _commands.Execute(cmd);
        if (parent is not null) parent.ReloadChildren();
        else Roots.Remove(SelectedNode);
        SelectedNode = parent;
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ApplyTextEdit()
    {
        if (SelectedNode?.Node is null) return;
        if (string.Equals(SelectedNode.Node.InlineText, SelectedNodeText, StringComparison.Ordinal)) return;
        _commands.Execute(new SetTextCommand(SelectedNode.Node, SelectedNodeText));
        SelectedNode.RefreshHeader();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ApplyRename()
    {
        if (SelectedNode?.Node is null || string.IsNullOrWhiteSpace(SelectedNodeName)) return;
        if (string.Equals(SelectedNode.Node.LocalName, SelectedNodeName, StringComparison.Ordinal)) return;
        _commands.Execute(new RenameNodeCommand(SelectedNode.Node, SelectedNodeName));
        SelectedNode.RefreshHeader();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void CommitAttribute(AttributeRowViewModel row)
    {
        row.Commit();
        SelectedNode?.RefreshHeader();
    }

    /// <summary>
    /// Recursively expands the entire subtree under the selected element so
    /// every descendant is visible. Child VMs are materialized lazily via
    /// EnsureChildrenLoaded as we walk, so the cost is proportional to the
    /// number of descendants actually expanded, not the whole document.
    /// Attribute rows aren't expandable and short-circuit.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasElementSelection))]
    private void ExpandSubtree()
    {
        if (SelectedNode is null || SelectedNode.IsAttribute) return;
        ExpandSubtree(SelectedNode);
    }

    public void ExpandSubtree(TreeNodeViewModel root)
    {
        if (root.IsAttribute) return;
        int count = 0;
        Walk(root);
        Status = $"Раскрыто дочерних узлов: {count}";

        void Walk(TreeNodeViewModel vm)
        {
            if (vm.IsAttribute) return;
            vm.EnsureChildrenLoaded();
            vm.IsExpanded = true;
            count++;
            // Take a snapshot — IsExpanded side effects may not mutate the
            // collection, but defensive copying keeps the iteration safe in
            // case future changes add reload behavior.
            var children = vm.Children.ToList();
            foreach (var c in children) Walk(c);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void CopyTag()
    {
        if (SelectedNode is null) return;
        var text = SelectedNode.IsAttribute
            ? "@" + (SelectedNode.Attribute?.QualifiedName ?? "")
            : SelectedNode.Node?.QualifiedName ?? "";
        if (!string.IsNullOrEmpty(text)) SetClipboardText(text);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void CopyValue()
    {
        if (SelectedNode is null) return;
        var text = SelectedNode.IsAttribute
            ? SelectedNode.Attribute?.Value ?? ""
            : SelectedNode.Node?.InlineText ?? "";
        SetClipboardText(text);
    }

    /// <summary>
    /// Wraps Clipboard.SetText so the rare COM-level
    /// "OpenClipboard failed" hiccup doesn't tear down the app — we just
    /// surface it in the status bar and let the user retry.
    /// </summary>
    private void SetClipboardText(string text)
    {
        try { Clipboard.SetText(text ?? ""); }
        catch (Exception ex) { Status = $"Не удалось скопировать: {ex.Message}"; }
    }

    /// <summary>
    /// Exports the whole document (respecting the active filter) to a JSON
    /// file. Attributes use "@" prefix; same-named siblings collapse into
    /// arrays; leaf-text-only elements become plain strings.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasFile))]
    private async Task ExportToJsonAsync()
    {
        if (_index is null) return;
        Func<long, bool>? visibility = _currentFilter is { } ctx ? ctx.IsVisible : null;
        var baseName = Path.GetFileNameWithoutExtension(FilePath ?? "document");
        var dlg = new SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json|All files (*.*)|*.*",
            FileName = $"{baseName}.json",
            DefaultExt = ".json",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            Status = "Экспорт в JSON…";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = _index;
            var json = await Task.Run(() => _jsonExportService.Serialize(snapshot, visibility));
            await _jsonExportService.WriteAsync(json, dlg.FileName);
            sw.Stop();
            Status = $"JSON сохранён: {new FileInfo(dlg.FileName).Length:N0} байт за {sw.ElapsedMilliseconds} мс";
        }
        catch (Exception ex)
        {
            Status = $"Ошибка экспорта: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка экспорта", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Exports just the selected element's subtree (or, for an attribute row,
    /// its owner) to JSON.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task ExportSelectedNodeToJsonAsync()
    {
        if (_index is null || SelectedNode is null) return;
        var node = SelectedNode.IsAttribute ? SelectedNode.Parent?.Node : SelectedNode.Node;
        if (node is null) return;

        Func<long, bool>? visibility = _currentFilter is { } ctx ? ctx.IsVisible : null;
        var baseName = Path.GetFileNameWithoutExtension(FilePath ?? "document");
        var dlg = new SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json|All files (*.*)|*.*",
            FileName = $"{baseName}.{node.LocalName}.json",
            DefaultExt = ".json",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            Status = $"Экспорт <{node.LocalName}> в JSON…";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = _index;
            var capturedNode = node;
            var json = await Task.Run(() => _jsonExportService.SerializeSubtree(snapshot, capturedNode, visibility));
            await _jsonExportService.WriteAsync(json, dlg.FileName);
            sw.Stop();
            Status = $"JSON сохранён: {new FileInfo(dlg.FileName).Length:N0} байт за {sw.ElapsedMilliseconds} мс";
        }
        catch (Exception ex)
        {
            Status = $"Ошибка экспорта: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка экспорта", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// "Inverted" export of the selected element's subtree — one row per
    /// leaf value, two columns (Тег, Значение). For attribute rows we use
    /// the owning element since attribute-only export is degenerate.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task ExportSelectedNodeToExcelAsync()
    {
        if (_index is null || SelectedNode is null) return;
        var node = SelectedNode.IsAttribute ? SelectedNode.Parent?.Node : SelectedNode.Node;
        if (node is null) return;

        Func<long, bool>? visibility = _currentFilter is { } ctx ? ctx.IsVisible : null;
        var baseName = Path.GetFileNameWithoutExtension(FilePath ?? "document");
        var dlg = new SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv|All files (*.*)|*.*",
            FileName = $"{baseName}.{node.LocalName}.vert.xlsx",
            DefaultExt = ".xlsx",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            Status = $"Экспорт <{node.LocalName}> в Excel (вертикально)…";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = _index;
            var capturedNode = node;
            var sheet = await Task.Run(() => _exportService.BuildVertical(snapshot, capturedNode, visibility));
            var isXlsx = dlg.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase);
            if (isXlsx)
                await _exportService.WriteExcelAsync(sheet, dlg.FileName);
            else
                await _exportService.WriteCsvAsync(sheet, dlg.FileName);
            sw.Stop();
            Status = $"Экспортировано: {sheet.Rows.Count:N0} строк за {sw.ElapsedMilliseconds} мс";
        }
        catch (Exception ex)
        {
            Status = $"Ошибка экспорта: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка экспорта", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private async Task ExportToExcelAsync()
    {
        if (_index is null) return;
        Func<long, bool>? visibility = _currentFilter is { } ctx ? ctx.IsVisible : null;
        // Use the document root as the "record" so every tag in the file
        // becomes a column. Repeating descendants still unfold into rows via
        // the export service's cross-join logic; singletons (e.g., ZGLV,
        // SCHET at the top level) are duplicated into every row.
        var record = _index.RootId is long rid ? _index.TryGet(rid)?.LocalName : null;
        if (record is null)
        {
            MessageBox.Show("Документ пуст — экспортировать нечего.",
                "Экспорт в Excel", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var baseName = Path.GetFileNameWithoutExtension(FilePath ?? "document");
        var dlg = new SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv|All files (*.*)|*.*",
            FileName = $"{baseName}.{record}.xlsx",
            DefaultExt = ".xlsx",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            Status = $"Экспорт в Excel ({record})…";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = _index;
            var sheet = await Task.Run(() => _exportService.Build(snapshot, record, visibility));
            var isXlsx = dlg.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase);
            if (isXlsx)
                await _exportService.WriteExcelAsync(sheet, dlg.FileName);
            else
                await _exportService.WriteCsvAsync(sheet, dlg.FileName);
            sw.Stop();
            Status = $"Экспортировано: {sheet.Rows.Count:N0} строк × {sheet.Columns.Count} колонок за {sw.ElapsedMilliseconds} мс";
        }
        catch (Exception ex)
        {
            Status = $"Ошибка экспорта: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка экспорта", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private async Task ComputeStatisticsAsync()
    {
        if (_index is null) return;
        // When a filter is active, scope stats to the visible subset so the
        // numbers match what the user sees in the tree.
        Func<long, bool>? visibility = _currentFilter is { } ctx ? ctx.IsVisible : null;
        var scope = visibility is null ? "всему документу" : "отфильтрованным узлам";
        Status = $"Расчет статистики по {scope}…";
        var snapshot = _index;
        var stats = await Task.Run(() => _statisticsService.Compute(snapshot, visibility));
        Statistics.Update(stats);
        Status = $"Статистика готова ({scope}): {stats.UniqueTags} уникальных тегов, {stats.TotalElements:N0} элементов";
    }

    [RelayCommand]
    private async Task ApplyFilterAsync()
    {
        if (_index is null || _filterEngine is null) return;
        FilterError = null;
        if (string.IsNullOrWhiteSpace(FilterExpression))
        {
            ClearFilter();
            return;
        }
        try
        {
            Status = "Применение фильтра…";
            var cond = FilterParser.Parse(FilterExpression);
            var sw = System.Diagnostics.Stopwatch.StartNew();

            // Heavy lifting (filter eval + ancestor/descendant walks) on a
            // background thread; UI rebuild happens on the dispatcher.
            var ctx = await Task.Run(() => BuildFilterContext(cond));
            sw.Stop();

            FilterMatchCount = ctx.MatchCount;
            // _currentFilter must be set BEFORE FilterActive — the
            // [NotifyCanExecuteChangedFor] on FilterActive re-evaluates
            // SaveFilteredAsCommand.CanExecute via CanSaveFiltered(), which
            // also requires _currentFilter to be non-null.
            _currentFilter = ctx;
            SelectedNode = null;
            FilterActive = true;
            BuildRootsWithFilter(ctx);
            Status = $"Фильтр: {ctx.MatchCount} совпадений за {sw.ElapsedMilliseconds} мс";
        }
        catch (Exception ex)
        {
            FilterError = ex.Message;
            FilterMatchCount = 0;
        }
    }

    private FilterContext BuildFilterContext(FilterCondition cond)
    {
        var matches = new HashSet<long>();
        var ancestors = new HashSet<long>();
        var visible = new HashSet<long>();
        var stack = new Stack<long>();

        foreach (var m in _filterEngine!.Find(cond))
        {
            if (!matches.Add(m.Id)) continue;
            visible.Add(m.Id);

            // ancestors of this match (until we hit one we've already recorded)
            var p = m.ParentId;
            while (p is long pid)
            {
                if (!ancestors.Add(pid)) break;
                visible.Add(pid);
                p = _index!.TryGet(pid)?.ParentId;
            }

            // entire descendant subtree is visible (so the matched branch is
            // shown in full)
            foreach (var c in _index!.GetChildIds(m.Id)) stack.Push(c);
            while (stack.Count > 0)
            {
                var x = stack.Pop();
                if (!visible.Add(x)) continue;
                foreach (var c in _index.GetChildIds(x)) stack.Push(c);
            }
        }

        return new FilterContext
        {
            VisibleIds = visible,
            AncestorIds = ancestors,
            MatchIds = matches,
        };
    }

    [RelayCommand]
    private void ClearFilter()
    {
        FilterExpression = "";
        FilterError = null;
        FilterMatchCount = 0;
        FilterActive = false;
        _currentFilter = null;
        SelectedNode = null;
        BuildRootsWithFilter(null);
    }

    private void BuildRootsWithFilter(FilterContext? ctx)
    {
        if (_index is null) return;
        Roots.Clear();
        if (_index.RootId is not long rid) return;
        var rootNode = _index.TryGet(rid);
        if (rootNode is null) return;

        var rootVm = new TreeNodeViewModel(_index, rootNode, null, ctx);
        Roots.Add(rootVm);
        rootVm.IsExpanded = true;
    }

    [RelayCommand]
    private void SaveFilter()
    {
        if (string.IsNullOrWhiteSpace(FilterExpression)) return;
        var dlg = new SaveFileDialog { Filter = "Filter (*.json)|*.json", FileName = "filter.json" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var cond = FilterParser.Parse(FilterExpression);
            File.WriteAllText(dlg.FileName, FilterSerializer.ToJson(cond));
            Status = "Фильтр сохранен";
        }
        catch (Exception ex)
        {
            FilterError = ex.Message;
        }
    }

    [RelayCommand]
    private void LoadFilter()
    {
        var dlg = new OpenFileDialog { Filter = "Filter (*.json)|*.json", CheckFileExists = true };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var json = File.ReadAllText(dlg.FileName);
            var cond = FilterSerializer.FromJson(json);
            FilterExpression = cond.Describe();
            ApplyFilterCommand.Execute(null);
        }
        catch (Exception ex)
        {
            FilterError = ex.Message;
        }
    }

    public bool HasSelection() => SelectedNode is not null;
    public bool HasElementSelection() => SelectedNode is { IsAttribute: false } and { Node: not null };

    private void RefreshSelected()
    {
        SelectedNode?.RefreshHeader();
        if (SelectedNode is not null)
        {
            // refresh the displayed attribute list and text
            OnSelectedNodeChanged(SelectedNode);
        }
        OnPropertyChanged(nameof(WindowTitle));
    }

    [RelayCommand]
    private void FindNext() => DoFind(+1, fromTop: false);

    [RelayCommand]
    private void FindPrevious() => DoFind(-1, fromTop: false);

    /// <summary>
    /// Walks forward in document order from the currently selected node and
    /// focuses the next node whose tag/name AND value match the selection.
    /// Wraps around once past the end. For element rows the value is the
    /// element's inline text; for attribute rows it's the attribute value.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void FindSameNext()
    {
        if (_index is null || SelectedNode is null) return;

        // Snapshot of doc-order nodes, reused across calls (same cache as DoFind).
        var key = $"{_index.GetHashCode()}:{_index.Count}";
        if (_searchSnapshot is null || _searchSnapshotKey != key)
        {
            _searchSnapshot = _index.EnumerateAll().ToList();
            _searchSnapshotKey = key;
        }
        var list = _searchSnapshot;
        if (list.Count == 0) { SearchStatus = "Дерево пусто"; return; }

        // What are we matching against?
        string matchName;
        string matchValue;
        bool matchAttribute = SelectedNode.IsAttribute;
        if (matchAttribute)
        {
            matchName = SelectedNode.Attribute?.QualifiedName ?? "";
            matchValue = SelectedNode.Attribute?.Value ?? "";
        }
        else
        {
            matchName = SelectedNode.Node?.LocalName ?? "";
            matchValue = SelectedNode.Node?.InlineText ?? "";
        }
        if (string.IsNullOrEmpty(matchName))
        {
            SearchStatus = "Нет тега для поиска";
            return;
        }

        // Locate the current node in the snapshot to know where "next" begins.
        var anchorId = SelectedNode.Node?.Id;
        int start = -1;
        if (anchorId is long aid)
        {
            for (int j = 0; j < list.Count; j++)
                if (list[j].Id == aid) { start = j; break; }
        }

        for (int step = 1; step <= list.Count; step++)
        {
            int idx = (start + step) % list.Count;
            var n = list[idx];
            if (_currentFilter is not null && !_currentFilter.IsVisible(n.Id)) continue;

            if (matchAttribute)
            {
                // Attribute matches sit on the parent element row, but we
                // still focus the element since attribute rows aren't first-
                // class nodes in the index.
                var attr = n.GetAttribute(matchName);
                if (attr is not null && string.Equals(attr, matchValue, StringComparison.Ordinal))
                {
                    FocusNode(n.Id);
                    SearchStatus = $"Найден @{matchName}=\"{Trim(matchValue, 40)}\"";
                    return;
                }
            }
            else
            {
                if (string.Equals(n.LocalName, matchName, StringComparison.Ordinal) &&
                    string.Equals(n.InlineText ?? "", matchValue, StringComparison.Ordinal))
                {
                    FocusNode(n.Id);
                    SearchStatus = $"Найден <{matchName}> = {Trim(matchValue, 40)}";
                    return;
                }
            }
        }

        SearchStatus = matchAttribute
            ? $"Больше нет @{matchName}=\"{Trim(matchValue, 40)}\""
            : $"Больше нет <{matchName}> со значением \"{Trim(matchValue, 40)}\"";
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s.Substring(0, n) + "…";

    private void DoFind(int direction, bool fromTop)
    {
        if (_index is null) return;
        var q = SearchText?.Trim() ?? "";
        if (q.Length == 0)
        {
            SearchStatus = "";
            return;
        }

        // Cache document-order snapshot, invalidated when the index identity or
        // node count changes (e.g., after edits).
        var key = $"{_index.GetHashCode()}:{_index.Count}";
        if (_searchSnapshot is null || _searchSnapshotKey != key)
        {
            _searchSnapshot = _index.EnumerateAll().ToList();
            _searchSnapshotKey = key;
        }
        var list = _searchSnapshot;
        if (list.Count == 0) { SearchStatus = "Дерево пусто"; return; }

        int start = fromTop ? -1 : _searchCursor;
        int i = start;
        for (int step = 0; step < list.Count; step++)
        {
            i += direction;
            if (i < 0) i = list.Count - 1;
            else if (i >= list.Count) i = 0;
            var n = list[i];
            // When a filter is active, only navigate among visible nodes.
            if (_currentFilter is not null && !_currentFilter.IsVisible(n.Id))
            {
                if (i == start) break;
                continue;
            }
            if (NodeMatchesSearch(n, q))
            {
                _searchCursor = i;
                FocusNode(n.Id);
                SearchStatus = $"Найдено {i + 1} / {list.Count}";
                return;
            }
            if (i == start) break;
        }
        SearchStatus = "Совпадений нет";
        Status = $"Поиск \"{q}\": ничего не найдено";
    }

    private static bool NodeMatchesSearch(XmlNodeRecord n, string q)
    {
        if (n.LocalName.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (n.InlineText is not null && n.InlineText.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var a in n.Attributes)
        {
            if (a.QualifiedName.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
            if (a.Value.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private void FocusNode(long id)
    {
        if (_index is null) return;
        var path = new List<long>();
        var cur = _index.TryGet(id);
        while (cur is not null)
        {
            path.Add(cur.Id);
            cur = cur.ParentId is long pid ? _index.TryGet(pid) : null;
        }
        path.Reverse();
        if (path.Count == 0) return;

        TreeNodeViewModel? current = Roots.FirstOrDefault(r => r.Node?.Id == path[0]);
        for (int i = 1; i < path.Count && current is not null; i++)
        {
            // Filter may have hidden ancestors — temporarily reveal them so the
            // selected node can be reached. Filter visibility is reapplied by
            // the user via "Применить фильтр" if they re-run it.
            current.IsVisible = true;
            current.EnsureChildrenLoaded();
            current.IsExpanded = true;
            current = current.Children.FirstOrDefault(c => c.Node?.Id == path[i]);
        }
        if (current is not null)
        {
            current.IsVisible = true;
            current.IsSelected = true;
            SelectedNode = current;
            FocusRequested?.Invoke();
        }
    }
}
