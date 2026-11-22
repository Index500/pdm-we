using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pdm.Client;
using Pdm.Client.Windows;
using Pdm.Contracts;

namespace Pdm.Explorer;

/// <summary>Logik des Explorers. Alle Serverzugriffe ueber <see cref="PdmClient"/> (gemeinsame Client-Bibliothek).</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly PdmClient _client;
    private readonly Dictionary<string, ImageSource?> _imageCache = new(StringComparer.Ordinal);
    private IReadOnlyList<DocumentSummary> _selection = Array.Empty<DocumentSummary>();

    public MainViewModel(PdmClient client, Uri server)
    {
        _client = client;
        _serverText = $"Server: {server}   Benutzer: {Environment.UserDomainName}\\{Environment.UserName}";
    }

    [ObservableProperty] private string _serverText;

    /// <summary>Version dieses Arbeitsplatzes (fuer die Pruefung gegen den Server).</summary>
    public static string ClientVersion => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "?";

    public ObservableCollection<ProjectItem> Projects { get; } = new();
    public ObservableCollection<DocumentRow> Documents { get; } = new();
    public ObservableCollection<DocumentVersionInfo> Versions { get; } = new();
    public ObservableCollection<PropertyRow> Properties { get; } = new();
    public ObservableCollection<FieldRow> Fields { get; } = new();
    // ---- Klassen, Ansichten, Mappen (E11)
    public IReadOnlyList<FilterOption> StateOptions { get; } =
        [new("Status: alle", null), new("In Arbeit", LifecycleState.InWork), new("In Prüfung", LifecycleState.InReview),
         new("Freigegeben", LifecycleState.Released), new("Ungültig", LifecycleState.Obsolete)];
    public IReadOnlyList<FilterOption> KindOptions { get; } =
        [new("Art: alle", null), new("Bauteil", DocumentKind.Part), new("Baugruppe", DocumentKind.Assembly), new("Zeichnung", DocumentKind.Drawing),
         new("HiCAD-Szene", DocumentKind.Scene), new("Ableitung", DocumentKind.Derived), new("Sonstiges", DocumentKind.Other)];
    public ObservableCollection<FilterOption> ClassOptions { get; } = new();
    public ObservableCollection<FilterOption> DocClassOptions { get; } = new();
    public ObservableCollection<FilterOption> ViewOptions { get; } = new();
    public ObservableCollection<CollectionInfo> Collections { get; } = new();

    [ObservableProperty] private FilterOption? _stateFilter;
    [ObservableProperty] private FilterOption? _kindFilter;
    [ObservableProperty] private FilterOption? _classFilter;
    [ObservableProperty] private bool _lockedOnly;

    /// <summary>Erweiterte Suchkriterien (Dialog „Erweitert …“), Teil der Ansicht.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AdvancedText), nameof(HasAdvanced))] private SearchCriteria? _advanced;

    private IReadOnlyList<FieldDefinitionInfo> _fieldDefinitions = [];

    public string AdvancedText => SearchDialog.Describe(Advanced, _fieldDefinitions);

    public bool HasAdvanced => Advanced is { IsEmpty: false };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteViewCommand))]
    private FilterOption? _selectedView;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteCollectionCommand), nameof(RemoveFromCollectionCommand))]
    private CollectionInfo? _selectedCollection;

    [ObservableProperty] private FilterOption? _docClass;

    /// <summary>Ausgeblendete Spalten der Dokumentliste (aus der Ansicht); das Fenster setzt die Sichtbarkeit.</summary>
    [ObservableProperty] private IReadOnlyList<string> _hiddenColumns = [];

    private bool _applyingFilters;
    private bool _loadingDocClass;

    // ---- Benutzer, Rollen, Aufgaben (E12)
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowUsersCommand))]
    private UserInfo? _me;

    [ObservableProperty] private string _meText = "";
    [ObservableProperty] private string _todoHeader = "ToDo";
    [ObservableProperty] private int _taskCount;
    [ObservableProperty] private bool _hasTasks;
    [ObservableProperty] private int _sidebarTab;
    public ObservableCollection<TaskRow> Tasks { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompleteTaskCommand))]
    private TaskRow? _selectedTask;

    // ---- Umlauf-Vermerk (E5)
    public ObservableCollection<IssueRow> Issues { get; } = new();
    [ObservableProperty] private string? _circulationSummary;
    [ObservableProperty] private bool _hasOutstanding;

    /// <summary>"3 überholte Ausgaben" in der Statuszeile (null = keine).</summary>
    [ObservableProperty] private string? _outstandingText;

    // ---- Beziehungen (E10)
    public ObservableCollection<RelationRow> Targets { get; } = new();
    public ObservableCollection<RelationRow> Sources { get; } = new();
    public ObservableCollection<RelationRow> ArticleLinks { get; } = new();
    [ObservableProperty] private string _targetsHeader = "Ziele";
    [ObservableProperty] private string _sourcesHeader = "Quellen";
    public ObservableCollection<SheetRow> Sheets { get; } = new();

    // ---- Bild je Blatt (0.50.0): im Reiter „Blätter“ das Bild des gewaehlten Blatts
    [ObservableProperty] private SheetRow? _selectedSheet;
    [ObservableProperty] private ImageSource? _sheetPreview;
    [ObservableProperty] private string _sheetPreviewHint = "";

    partial void OnSelectedSheetChanged(SheetRow? value) => _ = LoadSheetPreviewAsync(value);

    private async Task LoadSheetPreviewAsync(SheetRow? row)
    {
        SheetPreview = null;
        if (row is null) { SheetPreviewHint = ""; return; }
        if (row.Sheet.PreviewHash is not { } hash)
        {
            SheetPreviewHint = CurrentDoc?.CadSystem == CadSystem.HiCad
                ? "Für dieses Blatt gibt es noch kein Bild. Es entsteht im HiCAD-Plugin („Vorschau nachholen …“ oder automatisch nach dem Einchecken)."
                : "Blattbilder gibt es für HiCAD-Szenen mit mehreren Blättern.";
            return;
        }
        try
        {
            SheetPreviewHint = "Bild wird geladen …";
            var path = Path.Combine(ModelView.FileRoot, "blatt", hash + ".png");
            if (!File.Exists(path)) await _client.DownloadBlobAsync(hash, path);
            if (SelectedSheet != row) return;
            SheetPreview = Images.FromPng(await File.ReadAllBytesAsync(path));
            SheetPreviewHint = "";
        }
        catch (Exception ex)
        {
            if (SelectedSheet == row) SheetPreviewHint = "Bild nicht ladbar: " + ex.Message;
        }
    }

    public ObservableCollection<DerivativeRow> Derivatives { get; } = new();

    // ---- Artikel (E8)
    public ObservableCollection<ArticleRow> Articles { get; } = new();
    public ObservableCollection<DocumentSummary> ArticleDocuments { get; } = new();
    public ObservableCollection<DocumentSummary> ArticleDrawings { get; } = new();
    public IReadOnlyList<ArticleKind> ArticleKinds { get; } = Enum.GetValues<ArticleKind>();

    [ObservableProperty] private ArticleRow? _selectedArticle;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveArticleCommand), nameof(LinkArticleCommand))]
    private ArticleSummary? _currentArticle;

    [ObservableProperty] private string _articleName = "";
    [ObservableProperty] private ArticleKind _articleKind;
    [ObservableProperty] private string _articleStandard = "";
    [ObservableProperty] private string _articleHint = "";
    [ObservableProperty] private string _articlesHeader = "Artikel";
    public ObservableCollection<ArticleUsage> ArticleUsage { get; } = new();

    // ---- Struktur und Stueckliste (E9)
    public ObservableCollection<StructureRow> Structure { get; } = new();
    public ObservableCollection<BomRow> BomRows { get; } = new();
    public IReadOnlyList<string> BomModes { get; } = ["Strukturiert (wie im CAD)", "Teileliste (alle Ebenen)"];
    [ObservableProperty] private string _structureHeader = "Struktur";
    [ObservableProperty] private string _bomHint = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportBomCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportBomExcelCommand))]
    private BomInfo? _bom;

    [ObservableProperty] private int _bomModeIndex;

    /// <summary>Dokument, dessen Details rechts angezeigt werden (auch wenn es ueber die Artikelliste gewaehlt wurde).</summary>
    private Guid? _detailDocId;
    public ObservableCollection<JobRow> DocumentJobs { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenDerivativeCommand), nameof(SaveDerivativeCommand))]
    private DerivativeRow? _selectedDerivative;

    [ObservableProperty] private string _derivativesHeader = "Ableitungen & Umlauf";

    /// <summary>Fuer das Fenster „Aufträge“.</summary>
    public PdmClient Client => _client;

    public ObservableCollection<AuditEntryInfo> Audit { get; } = new();

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _status = "Bereit.";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private DocumentRow? _selected;
    [ObservableProperty] private ProjectItem? _selectedProject;
    [ObservableProperty] private string _detailTitle = "Kein Dokument ausgewählt";

    /// <summary>Dokument im Detailbereich (Kopf mit Nummer, Status-Etikett, Index ...); null bei Bibliotheksartikeln.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkDocumentCommand), nameof(IssueCommand), nameof(RecordIssueCommand))]
    [NotifyPropertyChangedFor(nameof(CurrentHint))]
    private DocumentSummary? _currentDoc;

    /// <summary>Hinweis (E13) im Detailkopf; leer = keiner.</summary>
    public string CurrentHint => CurrentDoc is { } d ? Texts.Hints(d.Hints) : "";
    [ObservableProperty] private ImageSource? _preview;
    [ObservableProperty] private string _previewHint = "";

    // ------------------------------------------------------------------ PDF-Ansicht

    /// <summary>Gewaehltes PDF des Dokuments (null = keins); geladen wird erst, wenn der Reiter „PDF“ offen ist.</summary>
    private PdfChoice? _pdf;
    private string? _latestBlobHash;

    [ObservableProperty] private string? _pdfPath;
    [ObservableProperty] private string _pdfHint = "";
    [ObservableProperty] private string? _pdfBanner;
    [ObservableProperty] private string _pdfInfo = "";
    [ObservableProperty] private bool _canRequestPdf;

    /// <summary>Reiter „PDF“ offen: Das Vorschaubild weicht, damit das PDF den Platz bekommt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowImagePreview))]
    private bool _pdfTabSelected;

    public bool ShowImagePreview => !PdfTabSelected && !ModelTabSelected;

    // ------------------------------------------------------------------ 3D-Ansicht (STEP)

    /// <summary>Gewaehltes 3D-Modell (null = keins); geladen wird erst, wenn der Reiter „3D“ offen ist.</summary>
    private ModelChoice? _model;
    private long _latestSize;
    /// <summary>Grosses Modell, das der Benutzer ausdruecklich laden lassen hat.</summary>
    private string? _modelConfirmedKey;

    [ObservableProperty] private string? _modelPath;
    [ObservableProperty] private bool _modelZUp;
    [ObservableProperty] private string _modelHint = "";
    [ObservableProperty] private string? _modelBanner;
    [ObservableProperty] private string _modelInfo = "";
    [ObservableProperty] private bool _canRequestModel;
    [ObservableProperty] private bool _modelNeedsConfirm;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowImagePreview))]
    private bool _modelTabSelected;

    /// <summary>Bei einer Zeichnung: das Modell, das sie darstellt (aus den Zielen); dessen STEP zeigt der Reiter „3D“.</summary>
    private DocumentSummary? _drawingModel;

    partial void OnModelTabSelectedChanged(bool value)
    {
        if (!value) return;
        // Zeichnung: Stand des Modells erst jetzt holen (beim Nachsehen alle 5 s nur, solange der Reiter offen ist)
        if (CurrentDoc is { Kind: DocumentKind.Drawing } doc && _drawingModel is { } model) _ = PickDrawingModelAsync(doc, model);
        _ = LoadModelAsync();
    }

    /// <summary>Wie <see cref="PickPdf"/>: Modell neu waehlen, Ansicht nur bei anderem Modell neu laden.</summary>
    private void PickModel(DocumentSummary doc, IReadOnlyList<DerivativeInfo> derivatives, IReadOnlyList<JobInfo> jobs)
    {
        if (doc.Kind == DocumentKind.Drawing)
        {
            if (_drawingModel is { } model)
            {
                // Hinweis sofort, die Abfrage des Modells nur bei offenem Reiter (oder noch ohne Auswahl)
                if (ModelTabSelected || _model is null) _ = PickDrawingModelAsync(doc, model);
                return;
            }
            ApplyModel(null, false, false, "Zu dieser Zeichnung ist kein Modell bekannt. Die Verweise stehen im Reiter „Ziele“.");
            return;
        }
        var choice = ModelChoice.Pick(doc, derivatives, _latestBlobHash, _latestSize);
        var jobOpen = jobs.Any(j => j.Format == DerivativeFormat.Step && j.Status is JobStatus.Queued or JobStatus.Running);
        ApplyModel(choice, jobOpen, ModelChoice.CanHaveModel(doc), "Zu diesem Dokument gibt es keine 3D-Ansicht.");
    }

    /// <summary>Zeichnung: STEP des dargestellten Modells (Version 0.49.0), mit dessen Auftraegen.</summary>
    private async Task PickDrawingModelAsync(DocumentSummary drawing, DocumentSummary model)
    {
        try
        {
            var derivatives = await _client.GetDerivativesAsync(model.Id);
            var jobs = await _client.GetJobsAsync(model.Id, openOnly: true, take: 20);
            if (_detailDocId != drawing.Id || _drawingModel?.Id != model.Id) return;
            var jobOpen = jobs.Any(j => j.Format == DerivativeFormat.Step);
            var choice = ModelChoice.Pick(model, derivatives, null);
            if (choice is not null) choice = choice with { Info = $"Modell der Zeichnung: {model.Number} {model.FileName} · {choice.Info}" };
            ApplyModel(choice, jobOpen, ModelChoice.CanHaveModel(model), "", model);
            if (jobOpen) _jobPoll.Start();   // die Zeichnung selbst hat keinen offenen Auftrag; so erscheint das STEP von selbst
        }
        catch (Exception ex)
        {
            if (_detailDocId == drawing.Id) ModelHint = "Modell der Zeichnung nicht ladbar: " + ex.Message;
        }
    }

    private void ApplyModel(ModelChoice? choice, bool jobOpen, bool canHave, string noModelHint, DocumentSummary? drawingModel = null)
    {
        CanRequestModel = canHave && !jobOpen && (choice is null || choice.Banner?.StartsWith("Veraltet") == true);
        ModelBanner = choice?.Banner;
        ModelInfo = choice?.Info ?? (drawingModel is null ? "" : $"Modell der Zeichnung: {drawingModel.Number} {drawingModel.FileName}");
        ModelZUp = choice?.ZUp ?? false;
        // 0.54.1: ab 300 MB gar nicht erst laden (Praxistest: 586 MB scheiterte nach 7 min am Speicher der Ansicht)
        var needsConfirm = choice is { IsLarge: true, IsTooLarge: false } && _modelConfirmedKey != choice.Key;
        ModelNeedsConfirm = needsConfirm;
        ModelHint = choice is { IsTooLarge: true }
                ? $"Das Modell ist {choice.Size / 1024 / 1024} MB groß – zu groß für die 3D-Ansicht im Explorer (sie schafft STEP-Dateien bis etwa 300 MB). Bitte im CAD-Programm ansehen."
            : needsConfirm ? $"Das Modell ist {choice!.Size / 1024 / 1024} MB groß. Die Ansicht braucht dafür viel Speicher und kann eine Weile rechnen."
            : choice is not null ? ""
            : jobOpen ? "Das STEP wird gerade erzeugt …"
            : canHave ? (drawingModel is null
                ? "Zu diesem Modell gibt es noch kein STEP. „STEP erzeugen“ legt einen Auftrag an, danach erscheint es hier."
                : $"Zum Modell {drawingModel.FileName} gibt es noch kein STEP. „STEP erzeugen“ legt einen Auftrag an, danach erscheint es hier.")
            : noModelHint;
        if (choice?.Key == _model?.Key) return;
        _model = choice;
        OpenModelWindowCommand.NotifyCanExecuteChanged();
        ModelPath = null;
        if (ModelTabSelected) _ = LoadModelAsync();
    }

    private void ClearModel()
    {
        _model = null;
        _drawingModel = null;
        _latestSize = 0;
        ModelPath = null;
        ModelBanner = null;
        ModelInfo = "";
        ModelHint = "";
        CanRequestModel = false;
        ModelNeedsConfirm = false;
        OpenModelWindowCommand.NotifyCanExecuteChanged();
    }

    /// <summary>STEP ins Temp-Verzeichnis holen (einmal je Ableitung bzw. Dateistand) und anzeigen. Grosse Modelle erst auf Knopfdruck.</summary>
    private async Task<string?> LoadModelAsync(bool confirmed = false)
    {
        if (_model is not { } m) return null;
        if (m.IsTooLarge) return null;
        if (m.IsLarge && !confirmed && _modelConfirmedKey != m.Key) return null;
        var path = Path.Combine(ModelView.FileRoot, m.Key, m.FileName);
        try
        {
            if (!File.Exists(path))
            {
                ModelHint = "STEP wird geladen …";
                await _client.DownloadBlobAsync(m.BlobHash, path);
            }
        }
        catch (Exception ex)
        {
            if (_model?.Key == m.Key) ModelHint = "STEP konnte nicht geladen werden: " + ex.Message;
            return null;
        }
        if (_model?.Key != m.Key) return null;    // inzwischen anderes Dokument
        ModelHint = "";
        if (ModelTabSelected) ModelPath = path;
        return path;
    }

    [RelayCommand]
    private async Task LoadLargeModelAsync()
    {
        if (_model is not { } m) return;
        _modelConfirmedKey = m.Key;
        ModelNeedsConfirm = false;
        await LoadModelAsync(confirmed: true);
    }

    [RelayCommand(CanExecute = nameof(HasModel))]
    private Task OpenModelWindowAsync() => RunAsync("Öffne 3D-Ansicht ...", async () =>
    {
        var title = $"{CurrentDoc?.Number}  {CurrentDoc?.FileName} – 3D ({_model?.FileName})";
        var banner = ModelBanner;
        var zUp = ModelZUp;
        if (_model is { IsTooLarge: true }) { Status = "Das Modell ist zu groß für die 3D-Ansicht im Explorer."; return; }
        if (_model is { } m) _modelConfirmedKey = m.Key;   // eigenes Fenster = ausdruecklich gewollt
        ModelNeedsConfirm = false;
        if (await LoadModelAsync(confirmed: true) is not { } path) return;
        new ModelWindow(path, zUp, title, banner) { Owner = Application.Current.MainWindow }.Show();
        Status = "3D-Ansicht im eigenen Fenster geöffnet.";
    });

    private bool HasModel() => _model is not null;

    [RelayCommand]
    private Task RequestStepAsync() => RunAsync("Fordere STEP an ...", async () =>
    {
        if (CurrentDoc is not { } doc) return;
        var target = doc.Kind == DocumentKind.Drawing && _drawingModel is { } m ? m : doc;   // Zeichnung: STEP des Modells
        await _client.RequestDerivativesAsync([target.Id], [DerivativeFormat.Step]);
        CanRequestModel = false;
        Status = $"STEP für {target.FileName} angefordert. Die 3D-Ansicht aktualisiert sich, sobald es fertig ist.";
        await LoadDerivativesAsync(doc);
    });

    partial void OnPdfTabSelectedChanged(bool value)
    {
        if (value) _ = LoadPdfAsync();
    }

    /// <summary>Nach dem Laden der Ableitungen (auch beim Nachsehen alle 5 s): PDF neu waehlen, Ansicht nur bei anderem PDF neu laden.</summary>
    private void PickPdf(DocumentSummary doc, IReadOnlyList<DerivativeInfo> derivatives, IReadOnlyList<JobInfo> jobs)
    {
        var choice = PdfChoice.Pick(doc, derivatives, _latestBlobHash);
        var pdfJobOpen = jobs.Any(j => j.Format == DerivativeFormat.Pdf && j.Status is JobStatus.Queued or JobStatus.Running);
        var drawing = doc.Kind is DocumentKind.Drawing or DocumentKind.Scene;
        CanRequestPdf = drawing && !pdfJobOpen && (choice is null || choice.Banner?.StartsWith("Veraltet") == true);
        PdfBanner = choice?.Banner;
        PdfInfo = choice?.Info ?? "";
        PdfHint = choice is not null ? ""
            : pdfJobOpen ? "Das PDF wird gerade erzeugt …"
            : drawing ? "Zu dieser Zeichnung gibt es noch kein PDF. „PDF erzeugen“ legt einen Auftrag an."
            : "Zu diesem Dokument gibt es kein PDF.";
        if (choice?.Key == _pdf?.Key && choice?.Sheets?.Id == _pdf?.Sheets?.Id) return;
        _pdf = choice;
        ResetPdfSheets();
        OpenPdfWindowCommand.NotifyCanExecuteChanged();
        PdfPath = null;
        if (PdfTabSelected) _ = LoadPdfAsync();
    }

    // ---- PDF je Blatt (0.52.0): Auswahl "Alle Blaetter" / "Blatt n" im Reiter „PDF“

    /// <summary>Eintraege der Blattauswahl; [0] = „Alle Blätter“ (Gesamt-PDF), dann je Einzel-PDF.</summary>
    public ObservableCollection<string> PdfSheetOptions { get; } = new();
    private readonly List<string> _pdfSheetFiles = new();
    private bool _resettingSheets;

    [ObservableProperty] private int _pdfSheetIndex;
    [ObservableProperty] private bool _hasPdfSheets;

    partial void OnPdfSheetIndexChanged(int value)
    {
        if (_resettingSheets) return;
        PdfPath = null;
        if (PdfTabSelected) _ = LoadPdfAsync();
    }

    private void ResetPdfSheets()
    {
        _resettingSheets = true;
        PdfSheetOptions.Clear();
        _pdfSheetFiles.Clear();
        PdfSheetIndex = 0;
        HasPdfSheets = false;
        _resettingSheets = false;
    }

    /// <summary>ZIP mit den Einzel-PDFs holen und entpacken (einmal je Ableitung), Auswahl fuellen.</summary>
    private async Task EnsurePdfSheetsAsync(PdfChoice p)
    {
        if (p.Sheets is not { } sheets || _pdfSheetFiles.Count > 0) return;
        var files = await ExtractSheetPdfsAsync(sheets);
        if (_pdf != p || files.Count < 2) return;
        _resettingSheets = true;
        PdfSheetOptions.Clear();
        PdfSheetOptions.Add("Alle Blätter");
        foreach (var f in files.OrderBy(f => f.Number))
        {
            PdfSheetOptions.Add(SheetIssue.Label(f.Number, Sheets.FirstOrDefault(s => s.Sheet.Index == f.Number)?.Sheet.Name));
            _pdfSheetFiles.Add(f.Path);
        }
        PdfSheetIndex = 0;
        _resettingSheets = false;
        HasPdfSheets = true;
    }

    /// <summary>"PDF je Blatt" (ZIP) einmal holen und entpacken; liefert die Einzel-PDFs nach Blattnummer.</summary>
    private async Task<List<(int Number, string Path)>> ExtractSheetPdfsAsync(DerivativeInfo sheets)
    {
        var dir = Path.Combine(Path.GetTempPath(), "PDM W+E", "Ansicht", "s-" + sheets.Id.ToString("N"));
        var zip = Path.Combine(dir, sheets.FileName);
        if (!File.Exists(zip)) await _client.DownloadBlobAsync(sheets.BlobHash, zip);
        var files = new List<(int Number, string Path)>();
        using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
        {
            foreach (var entry in archive.Entries.Where(e => e.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            {
                var target = Path.Combine(dir, entry.Name);
                if (!File.Exists(target)) System.IO.Compression.ZipFileExtensions.ExtractToFile(entry, target);
                files.Add((PdfChoice.SheetNumber(entry.Name) ?? files.Count + 1, target));
            }
        }
        return files.OrderBy(f => f.Number).ToList();
    }

    private void ClearPdf()
    {
        _pdf = null;
        ResetPdfSheets();
        _latestBlobHash = null;
        PdfPath = null;
        PdfBanner = null;
        PdfInfo = "";
        PdfHint = "";
        CanRequestPdf = false;
        OpenPdfWindowCommand.NotifyCanExecuteChanged();
    }

    /// <summary>PDF ins Temp-Verzeichnis holen (einmal je Ableitung bzw. Dateistand) und anzeigen.</summary>
    private async Task<string?> LoadPdfAsync()
    {
        if (_pdf is not { } p) return null;
        var path = Path.Combine(Path.GetTempPath(), "PDM W+E", "Ansicht", p.Key, p.FileName);
        try
        {
            if (!File.Exists(path))
            {
                PdfHint = "PDF wird geladen …";
                await _client.DownloadBlobAsync(p.BlobHash, path);
            }
        }
        catch (Exception ex)
        {
            if (_pdf?.Key == p.Key) PdfHint = "PDF konnte nicht geladen werden: " + ex.Message;
            return null;
        }
        if (_pdf?.Key != p.Key) return null;    // inzwischen anderes Dokument
        try { await EnsurePdfSheetsAsync(p); }
        catch (Exception ex) { Status = "PDF je Blatt nicht ladbar: " + ex.Message; }    // die Gesamt-PDF geht trotzdem
        if (_pdf != p) return null;
        if (PdfSheetIndex > 0 && PdfSheetIndex <= _pdfSheetFiles.Count) path = _pdfSheetFiles[PdfSheetIndex - 1];
        PdfHint = "";
        if (PdfTabSelected) PdfPath = path;
        return path;
    }

    [RelayCommand(CanExecute = nameof(HasPdf))]
    private Task OpenPdfWindowAsync() => RunAsync("Öffne PDF ...", async () =>
    {
        var sheet = PdfSheetIndex > 0 && PdfSheetIndex < PdfSheetOptions.Count ? " – " + PdfSheetOptions[PdfSheetIndex] : "";
        var title = $"{CurrentDoc?.Number}  {CurrentDoc?.FileName} – {_pdf?.FileName}{sheet}";
        var banner = PdfBanner;
        if (await LoadPdfAsync() is not { } path) return;
        new PdfWindow(path, title, banner) { Owner = Application.Current.MainWindow }.Show();
        Status = "PDF im eigenen Fenster geöffnet.";
    });

    private bool HasPdf() => _pdf is not null;

    [RelayCommand]
    private Task RequestPdfAsync() => RunAsync("Fordere PDF an ...", async () =>
    {
        if (CurrentDoc is not { } doc) return;
        await _client.RequestDerivativesAsync([doc.Id], [DerivativeFormat.Pdf]);
        CanRequestPdf = false;
        Status = $"PDF für {doc.FileName} angefordert. Die Ansicht aktualisiert sich, sobald es fertig ist.";
        await LoadDerivativesAsync(doc);
    });

    /// <summary>Mehrfachauswahl aus der Tabelle (z. B. Baugruppe mit Teilen freigeben).</summary>
    public void SetSelection(IReadOnlyList<DocumentRow> selection)
    {
        _selection = selection.Select(r => r.Summary).ToList();
        NotifyCommands();
    }

    partial void OnSelectedChanged(DocumentRow? value)
    {
        // Vorauswahl nach dem Laden: Die Tabelle meldet dann keine Markierung - das gewaehlte Dokument gilt als markiert
        if (value is not null && _selection.All(d => d.Id != value.Id) && _selection.Count <= 1) _selection = [value.Summary];
        _ = LoadDetailAsync(value?.Summary);
    }

    private bool _suppressProjectSearch;

    partial void OnSelectedProjectChanged(ProjectItem? value)
    {
        EditProjectCommand.NotifyCanExecuteChanged();
        ShowWorkspaceCommand.NotifyCanExecuteChanged();
        NewFromTemplateCommand.NotifyCanExecuteChanged();
        ExportDrawingListCommand.NotifyCanExecuteChanged();
        ExportProjectCommand.NotifyCanExecuteChanged();
        if (!_suppressProjectSearch && value is not null) SearchCommand.Execute(null);
    }

    // ------------------------------------------------------------------ Start, Suche, Projekte

    [RelayCommand]
    private Task StartAsync() => RunAsync("Lade Projekte ...", async () =>
    {
        await CheckServerVersionAsync();
        await LoadMeAsync();
        await ReloadTasksAsync();
        await LoadClassesViewsAsync();
        StartTaskPoll();
        await ReloadProjectsAsync(null);
        await SearchCoreAsync();
    });

    /// <summary>
    /// Passt dieser Arbeitsplatz zum Server? Bei anderem Schnittstellenstand ein klarer Hinweis statt spaeterer
    /// unverstaendlicher Fehler (Erweiterungsplan §9.3).
    /// </summary>
    private async Task CheckServerVersionAsync()
    {
        var info = await _client.GetServerInfoAsync();
        ServerText += $"   ·   Server {info.Version}, Arbeitsplatz {ClientVersion}";
        if (info.ApiLevel != PdmApiInfo.ApiLevel)
        {
            var what = info.ApiLevel > PdmApiInfo.ApiLevel ? "Bitte diesen Arbeitsplatz aktualisieren" : "Bitte den Server aktualisieren";
            MessageBox.Show(
                $"Arbeitsplatz ({ClientVersion}) und Server ({info.Version}) passen nicht zusammen.\n\n{what} (Setup erneut ausführen).",
                "PDM W+E – Version", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    [RelayCommand]
    private Task SearchAsync() => RunAsync("Suche ...", SearchCoreAsync);

    private async Task SearchCoreAsync()
    {
        var keepId = Selected?.Id;
        var filter = new DocumentFilter(Query, SelectedProject?.Project?.Id, StateFilter?.Value as LifecycleState?, KindFilter?.Value as DocumentKind?,
            (ClassFilter?.Value as ClassInfo)?.Id, SidebarTab == 2 ? SelectedCollection?.Id : null, LockedOnly, Advanced: Advanced,
            Folder: SelectedProject?.Repeat == true ? RepeatParts.FolderName : null);
        var result = await _client.SearchAsync(filter);
        var articles = await _client.SearchArticlesAsync(Query, SelectedProject?.Project?.Id);
        Articles.Clear();
        foreach (var a in articles) Articles.Add(new ArticleRow(a));
        ArticlesHeader = $"Artikel ({articles.Count})";
        Documents.Clear();
        foreach (var d in result) Documents.Add(new DocumentRow(d));
        Selected = Documents.FirstOrDefault(d => d.Id == keepId) ?? Documents.FirstOrDefault();
        Status = $"{result.Count} Dokument(e) gefunden" + (SelectedProject?.Project is { } p ? $" in Projekt {p.Number}" : "")
                 + (SelectedProject?.Repeat == true ? " unter den Wiederholteilen" : "")
                 + (filter.CollectionId is not null ? $" in Mappe „{SelectedCollection?.Name}“" : "")
                 + (SelectedView?.Value is ViewInfo v ? $" · Ansicht „{v.Name}“." : ".");
        _ = LoadThumbnailsAsync(Documents.ToList());
        await RefreshOutstandingAsync();
    }

    // ------------------------------------------------------------------ Umlauf-Vermerk (E5)

    private async Task RefreshOutstandingAsync()
    {
        try
        {
            var count = (await _client.GetOutstandingIssuesAsync()).Count;
            OutstandingText = count == 0 ? null : count == 1 ? "1 überholte Ausgabe" : $"{count} überholte Ausgaben";
        }
        catch (Exception) { OutstandingText = null; }
    }

    [RelayCommand]
    private Task ShowOutstandingAsync() => RunAsync("Lade überholte Ausgaben ...", async () =>
    {
        var project = SelectedProject?.Project;
        var issues = await _client.GetOutstandingIssuesAsync(project?.Id);
        new OutstandingWindow(issues, project?.Number, ShowDocument) { Owner = Application.Current.MainWindow }.Show();
        Status = $"{issues.Count} überholte Ausgabe(n)" + (project is null ? "." : $" in Projekt {project.Number}.");
    });

    /// <summary>Dokument rechts anzeigen (aus Fenstern wie „Überholte Ausgaben“).</summary>
    private async void ShowDocument(Guid id)
    {
        try
        {
            var row = Documents.FirstOrDefault(d => d.Id == id);
            if (row is not null) { Selected = row; return; }
            var doc = (await _client.GetDocumentAsync(id)).Summary;
            _selection = [doc];
            await LoadDetailAsync(doc);
        }
        catch (Exception ex) { Status = "Dokument nicht ladbar: " + ex.Message; }
    }

    /// <summary>
    /// Ausgeben: gewaehlte aktuelle Ableitung (sonst die Datei des neuesten freigegebenen Stands) per Outlook-Entwurf,
    /// Speichern oder Druck herausgeben und dabei im Umlauf vermerken.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasCurrentDoc))]
    private Task IssueAsync() => RunAsync("Gebe aus ...", async () =>
    {
        var doc = CurrentDoc!;
        var derivative = SelectedDerivative?.Info is { Current: true } d ? d : null;
        string fileName, blobHash, what;
        int? version = null;
        if (derivative is not null)
        {
            fileName = derivative.FileName;
            blobHash = derivative.BlobHash;
            what = $"{Texts.Format(derivative.Format)}: {fileName} · " + (derivative.Released ? $"Index {derivative.Revision}" : $"Entwurf (Version {derivative.Version})");
        }
        else
        {
            var versions = (await _client.GetDocumentAsync(doc.Id)).Versions;
            var v = versions.FirstOrDefault(x => x.ReleasedRevision is not null) ?? versions.First();
            version = v.Version;
            fileName = doc.FileName;
            blobHash = v.BlobHash;
            what = $"Datei {fileName} · " + (v.ReleasedRevision is { } r ? $"Index {r}" : $"Entwurf (Version {v.Version})")
                   + "   (für eine PDF-Ableitung diese zuerst oben auswählen)";
        }
        var dialog = new IssueDialog(what, await _client.GetRecipientsAsync(), recordOnly: false) { Owner = Application.Current.MainWindow };
        // 0.53.0: zur gewaehlten PDF die Einzel-PDFs desselben Stands anbieten
        var sheetZip = derivative is { Format: DerivativeFormat.Pdf } pdf ? PdfChoice.PickSheets(pdf, Derivatives.Select(r => r.Info)) : null;
        var sheetFiles = sheetZip is null ? [] : await ExtractSheetPdfsAsync(sheetZip);
        dialog.OfferSheets(sheetFiles.Select(f => (f.Number, SheetIssue.Label(f.Number, Sheets.FirstOrDefault(s => s.Sheet.Index == f.Number)?.Sheet.Name))).ToList());
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        if (dialog.SelectedSheets is { Count: > 0 } chosen)
        {
            await IssueSheetsAsync(doc, derivative!, dialog, sheetFiles.Where(f => chosen.Contains(f.Number)).ToList());
            return;
        }

        var temp = Path.Combine(Path.GetTempPath(), "PDM W+E", "Ausgaben", Guid.NewGuid().ToString("N"), fileName);
        string done;
        switch (dialog.Channel)
        {
            case IssueChannel.Download:
                var save = new SaveFileDialog { FileName = fileName, Title = $"{fileName} für {dialog.Recipient} speichern" };
                if (save.ShowDialog() != true) { Status = "Abgebrochen, nichts vermerkt."; return; }
                await _client.DownloadBlobAsync(blobHash, save.FileName);
                done = "gespeichert: " + save.FileName;
                break;
            case IssueChannel.Email:
                await _client.DownloadBlobAsync(blobHash, temp);
                done = MailDraft.TryOpen(temp, $"{doc.Number} {fileName}", $"Anbei {fileName}.")
                    ? "Outlook-Entwurf geöffnet (bitte dort senden)"
                    : MailDraft.ShowInFolder(temp);
                break;
            default:
                await _client.DownloadBlobAsync(blobHash, temp);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(temp) { Verb = "print", UseShellExecute = true });
                done = "an den Drucker geschickt";
                break;
        }
        var issue = await _client.AddIssueAsync(new IssueCreateRequest(doc.Id, dialog.Recipient, dialog.Channel, derivative?.Id, version, dialog.Note));
        Status = $"Ausgabe an {issue.Recipient} vermerkt ({(issue.Released ? "Index " + issue.Revision : "Entwurf")}), {done}.";
        await LoadDerivativesAsync(doc);
        await RefreshOutstandingAsync();
    });

    /// <summary>Einzelne Blaetter ausgeben (0.53.0): je Blatt eine PDF per Mail-Entwurf, in einen Ordner oder an den Drucker.</summary>
    private async Task IssueSheetsAsync(DocumentSummary doc, DerivativeInfo derivative, IssueDialog dialog, List<(int Number, string Path)> sheets)
    {
        var numbers = sheets.Select(s => s.Number).ToList();
        string done;
        switch (dialog.Channel)
        {
            case IssueChannel.Download:
                var folder = new OpenFolderDialog { Title = $"Ordner für {sheets.Count} Blatt-PDF(s) an {dialog.Recipient}" };
                if (folder.ShowDialog() != true) { Status = "Abgebrochen, nichts vermerkt."; return; }
                foreach (var s in sheets) File.Copy(s.Path, Path.Combine(folder.FolderName, Path.GetFileName(s.Path)), overwrite: true);
                done = $"{sheets.Count} Datei(en) gespeichert in {folder.FolderName}";
                break;
            case IssueChannel.Email:
                // eigene Kopie je Ausgabe (die Ansicht nutzt die entpackten Dateien weiter)
                var dir = Path.Combine(Path.GetTempPath(), "PDM W+E", "Ausgaben", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                var attachments = sheets.Select(s => { var t = Path.Combine(dir, Path.GetFileName(s.Path)); File.Copy(s.Path, t); return t; }).ToList();
                var label = numbers.Count == 1 ? $"Blatt {numbers[0]}" : $"Blätter {string.Join(", ", numbers)}";
                done = MailDraft.TryOpen(attachments, $"{doc.Number} {doc.FileName} – {label}", $"Anbei {label} von {doc.FileName}.")
                    ? "Outlook-Entwurf geöffnet (bitte dort senden)"
                    : MailDraft.ShowInFolder(attachments[0]);
                break;
            default:
                foreach (var s in sheets)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(s.Path) { Verb = "print", UseShellExecute = true });
                done = $"{sheets.Count} Blatt/Blätter an den Drucker geschickt";
                break;
        }
        var issue = await _client.AddIssueAsync(new IssueCreateRequest(doc.Id, dialog.Recipient, dialog.Channel, derivative.Id, null,
            SheetIssue.Note(numbers, dialog.Note)));
        Status = $"Ausgabe an {issue.Recipient} vermerkt ({(issue.Released ? "Index " + issue.Revision : "Entwurf")}, {SheetIssue.Note(numbers, null)}), {done}.";
        await LoadDerivativesAsync(doc);
        await RefreshOutstandingAsync();
    }

    [RelayCommand(CanExecute = nameof(HasCurrentDoc))]
    private Task RecordIssueAsync() => RunAsync("Vermerke Ausgabe ...", async () =>
    {
        var doc = CurrentDoc!;
        var derivative = SelectedDerivative?.Info is { Current: true } d ? d : null;
        var what = derivative is not null
            ? $"{Texts.Format(derivative.Format)}: {derivative.FileName} · " + (derivative.Released ? $"Index {derivative.Revision}" : $"Entwurf (Version {derivative.Version})")
            : $"{doc.FileName} · neuester freigegebener Stand" + (doc.Revision == "-" ? " (noch keiner: neueste Version)" : $" (Index {doc.Revision})");
        var dialog = new IssueDialog(what, await _client.GetRecipientsAsync(), recordOnly: true) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        var issue = await _client.AddIssueAsync(new IssueCreateRequest(doc.Id, dialog.Recipient, dialog.Channel, derivative?.Id, null, dialog.Note, dialog.IssuedAtUtc));
        Status = $"Ausgabe an {issue.Recipient} nachgetragen ({(issue.Released ? "Index " + issue.Revision : "Entwurf")}).";
        await LoadDerivativesAsync(doc);
        await RefreshOutstandingAsync();
    });

    /// <summary>
    /// Vollstaendiger Export des gewaehlten Projekts (Archiv, Kunde): Plan vom Server (Staende, Ableitungen, Hinweise), Rueckfrage
    /// mit Zusammenfassung, dann Ordner bzw. ZIP mit CAD, Ableitungen, Stuecklisten, Zeichnungsliste und Inhalt.xlsx.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasProject))]
    private Task ExportProjectAsync() => RunAsync("Export ...", async () =>
    {
        var project = SelectedProject!.Project!;
        var dialog = new ExportDialog(project, null) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        Status = "Stelle den Export zusammen ...";
        var plan = await _client.GetExportPlanAsync(new ExportPlanRequest(project.Id, dialog.Scope, dialog.IncludeObsolete));
        var options = dialog.Options;
        var derivatives = plan.Files.Sum(f => f.Derivatives.Count);
        var text = $"{plan.Files.Count} Dokument(e){(options.Cad ? "" : " (ohne CAD-Dateien)")}, {(options.Derivatives ? derivatives : 0)} Ableitung(en), "
                   + $"{(options.Boms ? plan.Files.Count(f => f.IsTop) : 0)} Stückliste(n)"
                   + $"\nZiel: {Path.Combine(dialog.Target, ProjectExport.FolderName(plan, DateTime.Now))}{(options.Zip ? ".zip" : "")}"
                   + (plan.Notes.Count == 0 ? "" : "\n\nHinweise (stehen auch in Inhalt.xlsx):\n• " + string.Join("\n• ", plan.Notes.Take(12)) + (plan.Notes.Count > 12 ? $"\n… und {plan.Notes.Count - 12} weitere" : ""));
        if (plan.Files.Count == 0)
        {
            MessageBox.Show(text + "\n\nNichts zu exportieren.", "PDM W+E – Projekt exportieren", MessageBoxButton.OK, MessageBoxImage.Information);
            Status = "Nichts zu exportieren.";
            return;
        }
        if (MessageBox.Show(text + "\n\nExportieren?", "PDM W+E – Projekt exportieren", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            Status = "Abgebrochen.";
            return;
        }

        Func<string, Task>? drawingList = null;
        if (dialog.DrawingList)
        {
            drawingList = async root =>
            {
                var list = await _client.GetDrawingListAsync(project.Id);
                if (list.Rows.Count == 0) return;
                var template = DrawingListExcel.FindTemplate(DrawingListExcel.FindOrderFolder(project.Number));
                DrawingListExcel.Write(list, template, Path.Combine(root, "Zeichnungsliste.xlsx"));
            };
        }
        var progress = new Progress<string>(m => Status = m);
        var result = await Task.Run(() => ProjectExport.RunAsync(_client, plan, dialog.Target, options, progress, drawingList));
        Status = $"Export fertig: {result.Files} Datei(en) in {result.Path}";
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", options.Zip ? $"/select,\"{result.Path}\"" : $"\"{result.Path}\"") { UseShellExecute = true });
    });

    /// <summary>Zeichnungsliste des gewaehlten Projekts in eure Excel-Vorlage schreiben (neue Datei, Vorlage bleibt unveraendert).</summary>
    [RelayCommand(CanExecute = nameof(HasProject))]
    private Task ExportDrawingListAsync() => RunAsync("Erstelle Zeichnungsliste ...", async () =>
    {
        var project = SelectedProject!.Project!;
        var list = await _client.GetDrawingListAsync(project.Id);
        var orderFolder = DrawingListExcel.FindOrderFolder(project.Number);
        var template = DrawingListExcel.FindTemplate(orderFolder);
        var folder = orderFolder is null ? null : Path.Combine(orderFolder, "06_Zeichnungen");
        var dialog = new SaveFileDialog
        {
            FileName = $"Zeichnungsliste_{project.Number}_{DateTime.Today:yyyy-MM-dd}.xlsx",
            Filter = "Excel-Arbeitsmappe (*.xlsx)|*.xlsx",
            InitialDirectory = folder is not null && Directory.Exists(folder) ? folder : orderFolder ?? "",
            Title = $"Zeichnungsliste {project.Number} speichern",
        };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        if (template is not null && string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(template), StringComparison.OrdinalIgnoreCase))
        {
            Status = "Die Vorlage wird nicht überschrieben. Bitte einen anderen Dateinamen wählen.";
            return;
        }
        DrawingListExcel.Write(list, template, dialog.FileName);
        Status = $"Zeichnungsliste mit {list.Rows.Count} Zeichnung(en) gespeichert: {dialog.FileName}"
                 + (template is null ? " (ohne Vorlage – keine Zeichnungsliste_Vorlage.xlsx gefunden)." : $" (Vorlage: {Path.GetFileName(template)}).");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
    });

    private bool HasProject() => SelectedProject?.Project is not null;

    private async Task ReloadProjectsAsync(Guid? select)
    {
        var keep = select ?? SelectedProject?.Project?.Id;
        var projects = await _client.GetProjectsAsync();
        _suppressProjectSearch = true;   // Liste neu aufbauen, ohne dabei jedes Mal zu suchen
        try
        {
            var repeat = SelectedProject?.Repeat == true;
            Projects.Clear();
            Projects.Add(new ProjectItem(null));
            Projects.Add(new ProjectItem(null, Repeat: true));                                  // Wiederholteile (0.72.0)
            foreach (var p in projects) Projects.Add(new ProjectItem(p));
            SelectedProject = (keep is null && repeat ? Projects[1] : null)
                              ?? Projects.FirstOrDefault(p => p.Project?.Id == keep) ?? Projects[0];
        }
        finally
        {
            _suppressProjectSearch = false;
        }
    }

    [RelayCommand]
    private Task NewProjectAsync() => RunAsync("Neues Projekt ...", async () =>
    {
        var dialog = new ProjectDialog(null, await _client.GetUsersAsync(), IsAdmin()) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        var created = await _client.CreateProjectAsync(dialog.Result!);
        await ReloadProjectsAsync(created.Id);
        await SearchCoreAsync();
        Status = $"Projekt {created.Number} angelegt" + (created.DocumentCount > 0 ? $", {created.DocumentCount} vorhandene Dokument(e) zugeordnet." : ".");
    });

    [RelayCommand(CanExecute = nameof(CanEditProject))]
    private Task EditProjectAsync() => RunAsync("Projekt ...", async () =>
    {
        var project = SelectedProject!.Project!;
        var dialog = new ProjectDialog(project, await _client.GetUsersAsync(), IsAdmin()) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        var saved = await _client.UpdateProjectAsync(project.Id, dialog.Result!);
        await ReloadProjectsAsync(saved.Id);
        await LoadDetailAsync(Selected?.Summary);
        Status = $"Projekt {saved.Number} gespeichert. Die Werte gelten für alle {saved.DocumentCount} Dokument(e)."
                 + (saved.Team is { Count: > 0 } t ? $" Team: {string.Join(", ", t.Select(Texts.ShortUser))}." : "");
    });

    private bool CanEditProject() => SelectedProject?.Project is not null;

    // ------------------------------------------------------------------ Einchecken aus dem Arbeitsordner

    [RelayCommand]
    private Task CheckInAsync()
    {
        var pick = new OpenFileDialog
        {
            Title = "Dateien einchecken (Referenzen von Inventor-Dateien werden automatisch mitgenommen)",
            Multiselect = true,
            Filter = "CAD-Dateien|*.iam;*.ipt;*.idw;*.dwg;*.ipn;*.sza;*.kra|Alle Dateien|*.*",
        };
        if (pick.ShowDialog() != true) return Task.CompletedTask;

        var root = WorkspaceCheckIn.FindWorkspaceRoot(pick.FileNames[0]);
        if (root is null)
        {
            var folder = new OpenFolderDialog { Title = "Arbeitsbereich wählen (Ordner, der die Auftragsordner enthält)" };
            if (folder.ShowDialog() != true) return Task.CompletedTask;
            root = folder.FolderName;
        }

        return RunAsync("Bereite Check-in vor ...", async () =>
        {
            var progress = new Progress<string>(s => Status = s);
            var plan = await Task.Run(() => WorkspaceCheckIn.Prepare(root, pick.FileNames, progress));

            // 0.56.0: Zeichnungen zu den Modellen anbieten (Referenzen zeigen nur von der Zeichnung zum Modell)
            var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var order in plan.Builder.LocalPaths.Select(WorkspaceCheckIn.Locate).OfType<WorkspaceLocation>().Select(l => l.OrderFolder).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (var e in await _client.GetWorkspaceAsync(order)) known[e.FolderPath + "/" + e.FileName] = e.BlobHash;
            }
            bool Unchanged(string path) => WorkspaceCheckIn.Locate(path) is { } l && known.TryGetValue(l.FolderPath + "/" + l.FileName, out var hash)
                                           && string.Equals(hash, FileHash.Sha256(path), StringComparison.OrdinalIgnoreCase);
            var models = plan.Builder.LocalPaths;
            var drawings = await Task.Run(() => WorkspaceCheckIn.FindDrawings(root, models, progress, skip: Unchanged));
            if (drawings.Count > 0)
            {
                var names = string.Join("\n", drawings.Take(12).Select(d => "• " + Path.GetFileName(d))) + (drawings.Count > 12 ? $"\n… und {drawings.Count - 12} weitere" : "");
                var text = (drawings.Count == 1 ? "Zu diesen Modellen gehört 1 Zeichnung" : $"Zu diesen Modellen gehören {drawings.Count} Zeichnungen")
                           + ", die neu oder geändert und nicht ausgewählt sind:\n\n" + names + "\n\nMit einchecken?";
                var answer = MessageBox.Show(text, "PDM W+E – Einchecken", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel) { Status = "Abgebrochen, nichts eingecheckt."; return; }
                if (answer == MessageBoxResult.Yes) plan = await Task.Run(() => WorkspaceCheckIn.Prepare(root, pick.FileNames.Concat(drawings), progress));
            }
            var summary = await Task.Run(() => plan.Builder.ExecuteAsync(_client, "Eingecheckt aus dem PDM-Explorer", progress: progress));
            await ReloadProjectsAsync(null);
            await SearchCoreAsync();
            var created = summary.Result.Files.Count(f => f.Created);
            Status = $"Eingecheckt: {summary.Result.Files.Count} Datei(en), {created} neu, {summary.NewVersions} neue Version(en), {summary.UploadedFiles} hochgeladen.";
            if (plan.Warnings.Count > 0)
            {
                var shown = plan.Warnings.Distinct().Take(15).ToList();
                var more = plan.Warnings.Distinct().Count() - shown.Count;
                MessageBox.Show(Status + "\n\nHinweise:\n• " + string.Join("\n• ", shown) + (more > 0 ? $"\n… und {more} weitere" : ""),
                    "PDM W+E – Einchecken", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        });
    }

    // ------------------------------------------------------------------ Sperren

    [RelayCommand(CanExecute = nameof(CanLock))]
    private async Task LockAsync()
    {
        if (!await ConfirmRepeatPartsAsync()) { Status = "Abgebrochen."; return; }
        await ForEachSelectedAsync("Ausgecheckt", d => _client.LockAsync(d.Id));
    }

    /// <summary>
    /// Wiederholteile (0.72.0) gehoeren keinem Auftrag, sondern werden von mehreren verwendet: Vor dem Auschecken die
    /// betroffenen Auftraege zeigen und bestaetigen lassen - sonst aendert jemand unbemerkt fuer alle mit.
    /// </summary>
    /// <returns>false = der Anwender hat abgebrochen.</returns>
    private async Task<bool> ConfirmRepeatPartsAsync()
    {
        var parts = _selection.Where(d => RepeatParts.Contains(d.FolderPath)).ToList();
        if (parts.Count == 0) return true;
        var lines = new List<string>();
        foreach (var d in parts)
        {
            var orders = RepeatParts.Orders((await _client.GetWhereUsedAsync(d.Id)).Select(w => w.FolderPath));
            lines.Add($"{d.Number} {d.FileName}: " + (orders.Count == 0 ? "zurzeit in keiner Baugruppe" : string.Join(", ", orders)));
        }
        return MessageBox.Show(
            "Wiederholteil: Die Änderung wirkt in allen Aufträgen, die es verwenden.\n\n" + string.Join("\n", lines)
            + "\n\nSoll der bisherige Stand dort bleiben, stattdessen „Neuer Index“.\n\nTrotzdem auschecken?",
            "PDM W+E – Wiederholteil", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
    }

    [RelayCommand(CanExecute = nameof(CanUnlock))]
    private Task UnlockAsync() => ForEachSelectedAsync("Sperre aufgehoben", d => _client.UnlockAsync(d.Id));

    private bool CanLock() => Can(PdmRole.Designer) && _selection.Count > 0 && _selection.All(d => d.LockedBy is null && d.State == LifecycleState.InWork);

    private bool CanUnlock() => Can(PdmRole.Designer) && _selection.Count > 0 && _selection.All(d => d.LockedBy is not null);

    /// <summary>Hat der angemeldete Benutzer die Rolle (Admin darf alles)? Vor dem Laden: ja - der Server prueft ohnehin.</summary>
    private bool Can(PdmRole role) => Me is null || Me.Has(role);

    // ------------------------------------------------------------------ Freigabe- und Aenderungswesen

    /// <summary>
    /// Zur Pruefung (Entscheidung 14): vorher den kommenden Index und alle abweichenden PDM-Felder in die Dateien im
    /// Auftragsordner schreiben und neu einchecken - der Pruefer sieht im Schriftkopf schon den richtigen Index.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private Task SubmitAsync() => RunAsync("Zur Prüfung ...", async () =>
    {
        var ids = _selection.Select(d => d.Id).ToList();
        var reviewers = (await _client.GetUsersAsync()).Where(u => u.Has(PdmRole.Reviewer)).ToList();
        var dialog = new StateDialog(LifecycleAction.Submit, Describe(_selection), reviewers, Me?.Login ?? "") { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        var plans = await _client.GetTransferPlanAsync(ids, forSubmit: true, changeNote: dialog.ChangeNote);
        var todo = plans.Where(p => p.Allowed && p.Values.Count > 0).ToList();
        var written = 0;
        if (todo.Count > 0)
        {
            var progress = new Progress<string>(m => Status = m);
            var transfer = await Task.Run(() => FieldTransfer.RunAsync(_client, todo, progress: progress));
            written = transfer.Written;
            var failed = transfer.Outcomes.Where(o => !o.Written).ToList();
            if (failed.Count > 0)
            {
                var text = "Bei diesen Dateien konnten Index und Felder nicht in den Schriftkopf geschrieben werden:" + Environment.NewLine + Environment.NewLine
                           + string.Join(Environment.NewLine, failed.Select(f => $"{f.Number} {f.FileName}: {f.Message}"))
                           + Environment.NewLine + Environment.NewLine + "Trotzdem zur Prüfung geben?";
                if (MessageBox.Show(text, "PDM W+E – Zur Prüfung", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    await SearchCoreAsync();
                    Status = "Nicht zur Prüfung gegeben.";
                    return;
                }
            }
        }
        var result = await _client.ChangeStateAsync(LifecycleAction.Submit, ids, dialog.Comment, assignTo: dialog.AssignTo, changeNote: dialog.ChangeNote);
        await RefreshAfterChangeAsync(result);
        await ReloadTasksAsync();
        Status = $"{result.Count} Dokument(e) zur Prüfung gegeben" + (written > 0 ? $", Index und Felder in {written} Datei(en) geschrieben" : "")
                 + $" – Prüfaufgabe an {(dialog.AssignTo is { } a ? Texts.ShortUser(a) : "alle Prüfer")}.";
    });

    private static string Describe(IReadOnlyList<DocumentSummary> docs) =>
        string.Join(", ", docs.Take(4).Select(d => $"{d.Number} {d.FileName}")) + (docs.Count > 4 ? $" und {docs.Count - 4} weitere" : "");

    // ------------------------------------------------------------------ Freigabepakete

    private bool CanPackage() => Can(PdmRole.Designer) && _selection.Count > 0 && _selection.Any(d => d.State == LifecycleState.InWork);

    /// <summary>
    /// Paket aus der Auswahl: Vorschlag vom Server (fehlende Teile, Zeichnungen, Hindernisse), Dialog, dann wie „Zur Prüfung“
    /// Index und Felder in die Dateien schreiben und das Paket anlegen.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPackage))]
    private Task CreatePackageAsync() => RunAsync("Stelle das Freigabepaket zusammen ...", async () =>
    {
        var plan = await _client.GetPackagePlanAsync(_selection.Select(d => d.Id));
        var reviewers = (await _client.GetUsersAsync()).Where(u => u.Has(PdmRole.Reviewer)).ToList();
        var dialog = new PackageDialog(plan, reviewers, Me?.Login ?? "") { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        var docs = dialog.Documents;
        var ids = docs.Select(d => d.Id).ToList();

        var transferPlans = await _client.GetTransferPlanAsync(ids, forSubmit: true, changeNote: dialog.ChangeNote);
        var todo = transferPlans.Where(p => p.Allowed && p.Values.Count > 0).ToList();
        var written = 0;
        if (todo.Count > 0)
        {
            var progress = new Progress<string>(m => Status = m);
            var transfer = await Task.Run(() => FieldTransfer.RunAsync(_client, todo, progress: progress));
            written = transfer.Written;
            var failed = transfer.Outcomes.Where(o => !o.Written).ToList();
            if (failed.Count > 0 && MessageBox.Show(
                    "Bei diesen Dateien konnten Index und Felder nicht in den Schriftkopf geschrieben werden:\n\n"
                    + string.Join("\n", failed.Select(f => $"{f.Number} {f.FileName}: {f.Message}")) + "\n\nTrotzdem zur Prüfung geben?",
                    "PDM W+E – Freigabepaket", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                await SearchCoreAsync();
                Status = "Paket nicht angelegt.";
                return;
            }
        }
        var package = await _client.CreatePackageAsync(new PackageCreateRequest(dialog.PackageTitle, ids, dialog.ChangeNote, dialog.AssignTo, dialog.Comment));
        await SearchCoreAsync();
        await ReloadTasksAsync();
        Status = $"Paket {package.Number} „{package.Title}“ mit {package.Documents.Count} Dokument(en) zur Prüfung gegeben"
                 + (written > 0 ? $", Index und Felder in {written} Datei(en) geschrieben" : "")
                 + $" – Prüfaufgabe an {(package.AssignedTo is { } a ? Texts.ShortUser(a) : "alle Prüfer")}.";
    });

    [RelayCommand]
    private void ShowPackages()
    {
        var window = new PackagesWindow(_client, Me) { Owner = Application.Current.MainWindow };
        window.Closed += async (_, _) =>
        {
            if (!window.Changed) return;
            await RunAsync("Aktualisiere ...", async () => { await SearchCoreAsync(); await ReloadTasksAsync(); });
        };
        window.Show();
    }

    [RelayCommand(CanExecute = nameof(CanReviewAction))]
    private Task RejectAsync() => ChangeStateAsync(LifecycleAction.Reject, "zurückgewiesen");

    [RelayCommand(CanExecute = nameof(CanReviewAction))]
    private Task ReleaseAsync() => ChangeStateAsync(LifecycleAction.Release, "freigegeben");

    [RelayCommand(CanExecute = nameof(CanReleasedAction))]
    private Task ReviseAsync() => ChangeStateAsync(LifecycleAction.Revise, "neuer Index in Arbeit");

    [RelayCommand(CanExecute = nameof(CanReleasedAction))]
    private Task ObsoleteAsync() => ChangeStateAsync(LifecycleAction.Obsolete, "auf ungültig gesetzt");

    private bool CanSubmit() => Can(PdmRole.Designer) && _selection.Count > 0 && _selection.All(d => d.State == LifecycleState.InWork && d.LockedBy is null);

    private bool CanReviewAction() => Can(PdmRole.Reviewer) && _selection.Count > 0 && _selection.All(d => d.State == LifecycleState.InReview);

    private bool CanReleasedAction() => _selection.Count > 0 && _selection.All(d => d.State == LifecycleState.Released);

    private Task ChangeStateAsync(LifecycleAction action, string done) => RunAsync("Statuswechsel ...", async () =>
    {
        var ids = _selection.Select(d => d.Id).ToList();
        string? comment = null;
        if (action == LifecycleAction.Reject)
        {
            var dialog = new StateDialog(action, Describe(_selection), [], Me?.Login ?? "") { Owner = Application.Current.MainWindow };
            if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
            comment = dialog.Comment;
        }
        var result = await _client.ChangeStateAsync(action, ids, comment);
        await RefreshAfterChangeAsync(result);
        await ReloadTasksAsync();
        Status = $"{result.Count} Dokument(e) {done}" + (action == LifecycleAction.Release ? $" (Index {string.Join(", ", result.Select(r => r.Revision).Distinct())})." : ".");
    });


    // ------------------------------------------------------------------ Loeschen (Papierkorb)

    /// <summary>Nur nie Freigegebenes: In Arbeit ohne Index. Der Server prueft zusaetzlich Verwendung und Sperren.</summary>
    private bool CanDelete() => Can(PdmRole.Designer) && _selection.Count > 0 && _selection.All(d => d.State == LifecycleState.InWork && d.Revision == "-");

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => RunAsync("Lösche ...", async () =>
    {
        var docs = _selection.ToList();
        var answer = MessageBox.Show(
            $"{docs.Count} Dokument(e) in den Papierkorb legen?\n\n{Describe(docs)}\n\n" +
            "Die Dateien im Arbeitsordner bleiben unverändert. Über „Papierkorb“ lässt sich das rückgängig machen.",
            "PDM W+E – Löschen", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) { Status = "Abgebrochen."; return; }
        var count = await _client.DeleteDocumentsAsync(docs.Select(d => d.Id));
        await SearchCoreAsync();
        Status = $"{count} Dokument(e) in den Papierkorb gelegt.";
    });

    // ------------------------------------------------------------------ Umbenennen / Verschieben

    private bool CanRename() => Can(PdmRole.Designer) && _selection.Count == 1 && _selection[0].State == LifecycleState.InWork && _selection[0].LatestVersion > 0;

    [RelayCommand(CanExecute = nameof(CanRename))]
    private Task RenameAsync() => RunAsync("Umbenennen ...", async () =>
    {
        var doc = _selection[0];
        var dialog = new RenameDialog(doc.Number, doc.FolderPath, doc.FileName, Documents.Select(d => d.Summary.FolderPath)) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }

        var plan = await DocumentRename.PreviewAsync(_client, doc.Id, dialog.FolderPath, dialog.FileName);
        var text = new System.Text.StringBuilder();
        text.AppendLine($"{plan.Number}  {plan.OldFolderPath}/{plan.OldFileName}");
        text.AppendLine($"   →  {plan.FolderPath}/{plan.FileName}");
        text.AppendLine();
        if (plan.Parents.Count == 0) text.AppendLine("Keine Baugruppe/Zeichnung verwendet die Datei.");
        else
        {
            text.AppendLine("Referenz wird nachgezogen und neu eingecheckt in:");
            foreach (var p in plan.Parents) text.AppendLine($"   {p.Number}  {p.FolderPath}/{p.FileName}");
        }
        text.AppendLine();
        text.AppendLine("Die Datei wird im Auftragsordner verschoben. Betroffene Dateien bitte vorher in Inventor schließen.");
        if (MessageBox.Show(text.ToString(), "PDM W+E – Umbenennen / Verschieben", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            Status = "Abgebrochen.";
            return;
        }

        var progress = new Progress<string>(m => Status = m);
        var outcome = await Task.Run(() => DocumentRename.RunAsync(_client, plan, progress: progress));
        await SearchCoreAsync();
        var row = Documents.FirstOrDefault(d => d.Id == doc.Id);
        if (row is not null) Selected = row;
        Status = $"{plan.Number} heißt jetzt {outcome.Plan.FolderPath}/{outcome.Plan.FileName} (Version {outcome.Plan.NewVersion})"
                 + (outcome.CheckIn is { } c ? $", {c.NewVersions} Verwender neu eingecheckt." : ".");
        if (outcome.Notes.Count > 0)
        {
            MessageBox.Show(Status + "\n\nHinweise:\n• " + string.Join("\n• ", outcome.Notes.Distinct().Take(15)),
                "PDM W+E – Umbenennen / Verschieben", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    });

    // ------------------------------------------------------------------ Kopieren mit neuer Nummer

    private bool CanCopy() => Can(PdmRole.Designer) && _selection.Count == 1 && _selection[0].LatestVersion > 0;

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private Task CopyAsync() => RunAsync("Stelle den Kopiersatz zusammen ...", async () =>
    {
        var doc = _selection[0];
        var plan = await _client.GetCopyPlanAsync(new CopyPlanRequest(doc.Id));
        var own = Projects.FirstOrDefault(p => p.Project is not null && p.Project.Id == doc.ProjectId)?.Project;     // Projekt des Originals vorschlagen
        var dialog = new CopyDialog(plan, Projects, own ?? SelectedProject?.Project) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true || dialog.OrderFolder is not { } orderFolder) { Status = "Abgebrochen."; return; }

        var progress = new Progress<string>(m => Status = m);
        var items = dialog.Items;
        CopyOutcome outcome;
        try
        {
            outcome = await Task.Run(() => DocumentCopy.RunAsync(_client, plan, items, Path.GetDirectoryName(orderFolder)!, progress: progress));
        }
        catch (CopyRejectedException ex)
        {
            Status = "Nicht kopiert.";
            MessageBox.Show(ex.Message, "PDM W+E – Kopieren", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        await ReloadProjectsAsync(dialog.Project?.Id);
        await SearchCoreAsync();
        var top = outcome.Copies.FirstOrDefault(c => c.Source.IsRoot);
        var row = top is null ? null : Documents.FirstOrDefault(d => d.Id == top.DocumentId);
        if (row is not null) Selected = row;
        Status = $"{outcome.Copies.Count} Datei(en) kopiert" + (top is null ? "." : $", {doc.Number} → {top.Number} {Path.GetFileName(top.Path)}.");
        var text = Status + "\n\n" + string.Join("\n", outcome.Copies.Take(25).Select(c => $"{c.Source.Number} {c.Source.FileName}  →  {c.Number} {Path.GetFileName(c.Path)}"))
                   + (outcome.Copies.Count > 25 ? $"\n… und {outcome.Copies.Count - 25} weitere" : "")
                   + (outcome.Notes.Count > 0 ? "\n\nHinweise:\n• " + string.Join("\n• ", outcome.Notes.Distinct().Take(15)) : "");
        MessageBox.Show(text, "PDM W+E – Kopieren", MessageBoxButton.OK, MessageBoxImage.Information);
    });

    // ------------------------------------------------------------------ Erweiterte Suche, Liste exportieren

    private async Task<IReadOnlyList<FieldDefinitionInfo>> FieldDefinitionsAsync()
    {
        if (_fieldDefinitions.Count == 0) _fieldDefinitions = await _client.GetFieldDefinitionsAsync();
        return _fieldDefinitions;
    }

    [RelayCommand]
    private Task AdvancedSearchAsync() => RunAsync("Erweiterte Suche ...", async () =>
    {
        var fields = await FieldDefinitionsAsync();
        var classes = ClassOptions.Select(o => o.Value).OfType<ClassInfo>();
        var dialog = new SearchDialog(fields, classes, Advanced) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        Advanced = dialog.Result;
        await SearchCoreAsync();
    });

    [RelayCommand]
    private Task ClearAdvancedAsync()
    {
        Advanced = null;
        return RunAsync("Suche ...", SearchCoreAsync);
    }

    /// <summary>Aktuelle Trefferliste mit allen PDM-Feldern als Excel-Datei.</summary>
    [RelayCommand]
    private Task ExportListAsync() => RunAsync("Exportiere ...", async () =>
    {
        var docs = Documents.Select(d => d.Summary).ToList();
        if (docs.Count == 0) { Status = "Die Liste ist leer."; return; }
        var dialog = new SaveFileDialog
        {
            Title = "Trefferliste als Excel speichern",
            Filter = "Excel-Datei|*.xlsx",
            FileName = $"PDM-Liste_{(SelectedProject?.Project?.Number is { } n ? n + "_" : "")}{DateTime.Now:yyyy-MM-dd}.xlsx",
        };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        var fields = await FieldDefinitionsAsync();
        var values = (await _client.GetFieldValuesAsync(docs.Select(d => d.Id))).ToDictionary(v => v.DocumentId, v => v.Values);
        var title = "PDM W+E – " + (SelectedView?.Value is ViewInfo view ? $"Ansicht „{view.Name}“" : "Dokumente")
                    + (string.IsNullOrEmpty(AdvancedText) ? "" : " · " + AdvancedText);
        await Task.Run(() => DocumentListExcel.Write(dialog.FileName, docs, fields, values, title));
        Status = $"{docs.Count} Dokument(e) exportiert: {dialog.FileName}";
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
    });

    [RelayCommand]
    private void ShowTrash()
    {
        var window = new TrashWindow(_client, IsAdmin()) { Owner = Application.Current.MainWindow };
        window.Closed += async (_, _) => { if (window.Changed) await RunAsync("Aktualisiere ...", SearchCoreAsync); };
        window.Show();
    }
    // ------------------------------------------------------------------ PDM-Felder

    [RelayCommand]
    private Task SaveFieldsAsync() => RunAsync("Speichere Felder ...", async () =>
    {
        var doc = Selected?.Summary;
        var dirty = Fields.Where(f => f.IsDirty).ToList();
        if (doc is null || dirty.Count == 0) { Status = "Keine geänderten Felder."; return; }
        var result = await _client.SetFieldsAsync(doc.Id, dirty.ToDictionary(f => f.Info.Key, f => f.Value));
        ShowFields(result);
        Status = $"{dirty.Count} Feld(er) gespeichert. In die Datei: Inventor über „In Datei übertragen …“, HiCAD im Plugin über „Felder übernehmen“.";
    });

    private void ShowFields(IReadOnlyList<DocumentFieldInfo> fields)
    {
        _loadingDocClass = true;
        DocClass = DocClassOptions.FirstOrDefault(o => (o.Value as ClassInfo)?.Id == CurrentDoc?.ClassId) ?? DocClassOptions.FirstOrDefault();
        _loadingDocClass = false;
        Fields.Clear();
        foreach (var f in fields) Fields.Add(new FieldRow(f));
    }

    // ------------------------------------------------------------------ Herunterladen

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private Task DownloadAsync() => RunAsync("Lade herunter ...", async () =>
    {
        var doc = Selected!.Summary;
        var detail = await _client.GetDocumentAsync(doc.Id);
        var latest = detail.Versions.First();
        var dialog = new SaveFileDialog { FileName = doc.FileName, Title = $"{doc.Number} Version {latest.Version} speichern unter" };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        await _client.DownloadBlobAsync(latest.BlobHash, dialog.FileName);
        Status = $"{doc.FileName} (Version {latest.Version}) gespeichert: {dialog.FileName}";
    });

    private bool CanDownload() => Selected?.Summary is { LatestVersion: > 0 };

    // ------------------------------------------------------------------ Artikel (E8)

    /// <summary>Artikel in der Liste gewaehlt: sein Hauptdokument rechts anzeigen.</summary>
    partial void OnSelectedArticleChanged(ArticleRow? value)
    {
        if (value is null) return;
        if (value.Summary.MainDocument is not { } main)
        {
            _ = ShowLibraryArticleAsync(value.Summary);       // Normteil/Kaufteil ohne Dokument (E9)
            return;
        }
        var row = Documents.FirstOrDefault(d => d.Id == main.Id);
        if (row is not null)
        {
            Selected = row;
            return;
        }
        _selection = [main];
        _ = LoadDetailAsync(main);
    }

    private async Task LoadArticleAsync(DocumentSummary doc)
    {
        ArticleDocuments.Clear();
        ArticleDrawings.Clear();
        ArticleUsage.Clear();
        CurrentArticle = null;
        if (doc.ArticleId is not { } id)
        {
            ArticleName = "";
            ArticleStandard = "";
            ArticleHint = doc.Kind == DocumentKind.Drawing
                ? "Zeichnungen beschreiben keinen eigenen Artikel. Den Artikel zeigt das Modell (Reiter „Modelle“)."
                : "Dieses Dokument beschreibt keinen Artikel.";
            return;
        }
        var detail = await _client.GetArticleAsync(id);
        if (_detailDocId != doc.Id) return;
        ShowArticleDetail(detail);
    }

    private void ShowRelations(RelationsInfo relations)
    {
        Targets.Clear(); Sources.Clear();
        _drawingModel = CurrentDoc?.Kind == DocumentKind.Drawing ? ModelChoice.MainModel(relations.Targets) : null;
        foreach (var r in relations.Targets) Targets.Add(new RelationRow(r));
        foreach (var r in relations.Sources) Sources.Add(new RelationRow(r));
        TargetsHeader = $"Ziele ({relations.Targets.Count})";
        SourcesHeader = $"Quellen ({relations.Sources.Count})";
    }

    private async Task LoadArticleLinksAsync(Guid articleId)
    {
        var relations = await _client.GetArticleRelationsAsync(articleId);
        if (CurrentArticle?.Id != articleId) return;
        ArticleLinks.Clear();
        foreach (var r in relations.Targets.Where(t => t.Manual)) ArticleLinks.Add(new RelationRow(r));
    }

    private void ShowArticleDetail(ArticleDetail detail)
    {
        ShowArticle(detail.Article);
        ArticleDocuments.Clear(); ArticleDrawings.Clear(); ArticleUsage.Clear();
        foreach (var d in detail.Documents) ArticleDocuments.Add(d);
        foreach (var d in detail.Drawings) ArticleDrawings.Add(d);
        foreach (var u in detail.Usage ?? []) ArticleUsage.Add(u);
        _ = LoadArticleLinksAsync(detail.Article.Id);
    }

    // ------------------------------------------------------------------ Verknuepfen (E10)

    [RelayCommand(CanExecute = nameof(HasCurrentDoc))]
    private Task LinkDocumentAsync() => LinkAsync(CurrentDoc!.Id, null, $"{CurrentDoc!.Number} {CurrentDoc.FileName}");

    private bool HasCurrentDoc() => CurrentDoc is not null;

    [RelayCommand(CanExecute = nameof(HasCurrentArticle))]
    private Task LinkArticleAsync() => LinkAsync(null, CurrentArticle!.Id, $"Artikel {CurrentArticle!.Number} „{CurrentArticle.Name}“");

    private bool HasCurrentArticle() => CurrentArticle is not null;

    private Task LinkAsync(Guid? sourceDocument, Guid? sourceArticle, string sourceText) => RunAsync("Verknüpfe ...", async () =>
    {
        var dialog = new LinkDialog(_client, sourceText) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true || dialog.Target is not { } target) { Status = "Abgebrochen."; return; }
        await _client.AddRelationAsync(new RelationCreateRequest(sourceDocument, sourceArticle, target.Id, dialog.RelationType, dialog.Note));
        Status = $"{RelationTypes.Text(dialog.RelationType)} verknüpft: {target.Number} {target.FileName}";
        await ReloadRelationsAsync();
    });

    [RelayCommand]
    private Task UnlinkAsync(RelationRow? row) => RunAsync("Löse Verknüpfung ...", async () =>
    {
        if (row?.Info.Id is not { } id)
        {
            Status = "Nur frei gesetzte Verknüpfungen (orange) lassen sich lösen. Referenzen, Ableitungen und Struktur kommen aus den Daten.";
            return;
        }
        if (MessageBox.Show($"Verknüpfung „{row.TypeText}“ zu {row.Number} {row.Name} lösen?", "PDM W+E",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await _client.RemoveRelationAsync(id);
        Status = $"Verknüpfung gelöst: {row.Number} {row.Name}";
        await ReloadRelationsAsync();
    });

    private async Task ReloadRelationsAsync()
    {
        if (CurrentDoc is { } doc) ShowRelations(await _client.GetRelationsAsync(doc.Id));
        if (CurrentArticle is { } article) await LoadArticleLinksAsync(article.Id);
    }

    /// <summary>Doppelklick in Ziele/Quellen: Dokument rechts anzeigen, Ableitung oeffnen, Artikel anzeigen.</summary>
    public void OpenRelation(RelationRow row)
    {
        if (row.Info.Document is { } doc)
        {
            var listRow = Documents.FirstOrDefault(d => d.Id == doc.Id);
            if (listRow is not null) { Selected = listRow; return; }
            _selection = [doc];
            _ = LoadDetailAsync(doc);
        }
        else if (row.Info.Derivative is { } d)
        {
            SelectedDerivative = new DerivativeRow(d);
            OpenDerivativeCommand.Execute(null);
        }
        else if (row.Info.Article is { } a)
        {
            if (a.MainDocument is { } main) { _selection = [main]; _ = LoadDetailAsync(main); }
            else _ = ShowLibraryArticleAsync(a);
        }
    }

    /// <summary>Bibliotheksartikel (Normteil, Kaufteil) hat kein Hauptdokument: nur den Reiter „Artikel“ fuellen.</summary>
    private async Task ShowLibraryArticleAsync(ArticleSummary article)
    {
        _detailDocId = null;
        var token = ++_loadToken;
        ClearDetails();
        Preview = null;
        PreviewHint = "Bibliotheksteil ohne Dokument";
        CurrentDoc = null;
        DetailTitle = $"{article.Number}  {article.Name}   ({Texts.Kind(article.Kind)}{(article.StandardDesignation is { } n ? ", " + n : "")})";
        NotifyCommands();
        try
        {
            var detail = await _client.GetArticleAsync(article.Id);
            if (token != _loadToken) return;     // inzwischen anderes gewaehlt
            ShowArticleDetail(detail);
        }
        catch (Exception ex)
        {
            Status = "Fehler beim Laden des Artikels: " + ex.Message;
        }
    }

    private void ShowArticle(ArticleSummary a)
    {
        CurrentArticle = a;
        ArticleName = a.Name;
        ArticleKind = a.Kind;
        ArticleStandard = a.StandardDesignation ?? "";
        ArticleHint = a.MainDocument is null && a.State == LifecycleState.Released
            ? "Bibliotheksartikel (Normteil/Kaufteil): einmal geführt, in allen Aufträgen wiederverwendet, direkt freigegeben. Benennung und Teiletyp bleiben pflegbar."
            : a.State == LifecycleState.InWork
            ? "Benennung, Teiletyp und Normbezeichnung werden im PDM gepflegt. Die Sachnummer kommt aus der Datei (Part Number)."
            : $"{StateTextConverter.Text(a.State)} mit Index {a.Revision}: Änderungen erst nach „Neuer Index“ am Hauptdokument.";
    }

    [RelayCommand(CanExecute = nameof(CanSaveArticle))]
    private Task SaveArticleAsync() => RunAsync("Speichere Artikel ...", async () =>
    {
        var saved = await _client.UpdateArticleAsync(CurrentArticle!.Id, new ArticleSaveRequest(ArticleName, ArticleKind, ArticleStandard));
        ShowArticle(saved);
        var row = Articles.FirstOrDefault(r => r.Id == saved.Id);
        if (row is not null) Articles[Articles.IndexOf(row)] = new ArticleRow(saved);
        Status = $"Artikel {saved.Number} gespeichert.";
    });

    private bool CanSaveArticle() => CurrentArticle is { State: LifecycleState.InWork } or { MainDocument: null };

    // ------------------------------------------------------------------ Struktur und Stueckliste (E9)

    partial void OnBomModeIndexChanged(int value)
    {
        if (Bom is { } current) _ = LoadBomAsync(current.Assembly);
    }

    private async Task LoadBomAsync(DocumentSummary doc)
    {
        var mode = BomModeIndex == 1 ? BomMode.PartsOnly : BomMode.Structured;
        var bom = await _client.GetBomAsync(doc.Id, mode);
        if (_detailDocId != doc.Id) return;
        Bom = bom;
        BomRows.Clear();
        foreach (var r in bom.Rows) BomRows.Add(r);
        BomHint = bom.Rows.Count == 0
            ? "Keine Struktur gespeichert. Die Baugruppe einmal neu einchecken (auch unverändert), dann wird die Struktur nachgetragen."
            : $"{bom.Rows.Count} Positionen aus Version {bom.Version}"
              + (mode == BomMode.Structured
                  ? ". Pos.-Nr. und Mengen wie in der CAD-Stückliste" + (bom.Rows.Any(r => r.Level > 0) ? ", eingerückt je Baugruppe (Menge je Baugruppe)." : ".")
                  : ". Mengen über alle Ebenen multipliziert.");
    }

    [RelayCommand(CanExecute = nameof(HasBom))]
    private void ExportBom()
    {
        var bom = Bom!;
        var suffix = bom.Mode == BomMode.Structured ? "Stueckliste" : "Teileliste";
        var dialog = new SaveFileDialog
        {
            FileName = $"{Path.GetFileNameWithoutExtension(bom.Assembly.FileName)}_{suffix}_v{bom.Version}.csv",
            Filter = "CSV für Excel (*.csv)|*.csv",
            Title = "Stückliste exportieren",
        };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        File.WriteAllText(dialog.FileName, BomCsv.Create(bom), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Status = $"Stückliste gespeichert: {dialog.FileName} ({bom.Rows.Count} Positionen)";
    }

    /// <summary>
    /// Stueckliste als Excel (E14): Vorlage "Stueckliste_Vorlage.xlsx" aus dem Auftragsordner bzw. ProgramData\PDM W+E\Vorlagen,
    /// sonst eine schlichte Liste im Stil der Zeichnungsliste. Neue Datei im Auftragsordner (06_Zeichnungen), Vorlage bleibt.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasBom))]
    private Task ExportBomExcelAsync() => RunAsync("Erstelle Stückliste ...", async () =>
    {
        var bom = Bom!;
        var project = bom.Assembly.ProjectId is { } pid ? (await _client.GetProjectsAsync()).FirstOrDefault(p => p.Id == pid) : null;
        var orderFolder = project is null ? null : Pdm.Client.Windows.LocalWorkspace.FindOrderFolder(project.Number);
        var template = Pdm.Client.Windows.BomExcel.FindTemplate(orderFolder);
        var folder = orderFolder is null ? null : Path.Combine(orderFolder, "06_Zeichnungen");
        var suffix = bom.Mode == BomMode.Structured ? "Stueckliste" : "Teileliste";
        var dialog = new SaveFileDialog
        {
            FileName = $"{Path.GetFileNameWithoutExtension(bom.Assembly.FileName)}_{suffix}_v{bom.Version}_{DateTime.Today:yyyy-MM-dd}.xlsx",
            Filter = "Excel-Arbeitsmappe (*.xlsx)|*.xlsx",
            InitialDirectory = folder is not null && Directory.Exists(folder) ? folder : orderFolder ?? "",
            Title = "Stückliste als Excel speichern",
        };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        if (template is not null && string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(template), StringComparison.OrdinalIgnoreCase))
        {
            Status = "Die Vorlage wird nicht überschrieben. Bitte einen anderen Dateinamen wählen.";
            return;
        }
        var head = new Pdm.Client.Windows.BomHead(project?.Number ?? bom.Assembly.ProjectNumber, project?.Customer, project?.Name,
            Environment.UserName, DateTime.Today);
        Pdm.Client.Windows.BomExcel.Write(bom, head, template, dialog.FileName);
        Status = $"Stückliste mit {bom.Rows.Count} Position(en) gespeichert: {dialog.FileName}"
                 + (template is null ? " (ohne Vorlage – keine Stueckliste_Vorlage.xlsx gefunden)." : $" (Vorlage: {Path.GetFileName(template)}).");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
    });

    private bool HasBom() => Bom is { Rows.Count: > 0 };

    // ------------------------------------------------------------------ Ableitungen (E4)

    /// <summary>Ableitungen fuer die markierten Dokumente anfordern. Parameter: "Standard", "Pdf", "Dwg", "Step" oder "Dxf".</summary>
    [RelayCommand(CanExecute = nameof(CanDerive))]
    private Task DeriveAsync(string? format) => RunAsync("Fordere Ableitungen an ...", async () =>
    {
        var formats = Enum.TryParse<DerivativeFormat>(format, out var f) ? new[] { f } : null;
        var docs = _selection.ToList();
        if (f == DerivativeFormat.Preview && formats is not null)
        {
            // 0.54.0: Vorschau nur fuer HiCAD-Szenen; andere markierte Dokumente still uebergehen
            docs = docs.Where(d => d.CadSystem == CadSystem.HiCad && d.Kind == DocumentKind.Scene).ToList();
            if (docs.Count == 0) { Status = "Vorschau als Auftrag gibt es nur für HiCAD-Szenen. Inventor-Dateien bringen ihr Bild beim Einchecken mit."; return; }
        }
        var jobs = await _client.RequestDerivativesAsync(docs.Select(d => d.Id), formats);
        Status = (jobs.Count == 1 ? "1 Auftrag" : $"{jobs.Count} Aufträge") + $" an den Worker: {string.Join(", ", jobs.Select(j => $"{j.FileName} → {Texts.Format(j.Format)}"))}";
        await LoadDerivativesAsync(Selected?.Summary);
    });

    private bool CanDerive() => _selection.Count > 0 && !IsBusy;

    /// <summary>Fehlende Vorschau- und Blattbilder aller HiCAD-Szenen anfordern (gewaehltes Projekt, sonst alle); erzeugt das HiCAD-Plugin.</summary>
    [RelayCommand]
    private Task RequestMissingPreviewsAsync() => RunAsync("Fordere Vorschauen an ...", async () =>
    {
        var project = SelectedProject?.Project;
        var scope = project is null ? "aller Projekte" : $"im Projekt {project.Number}";
        if (MessageBox.Show($"Für alle HiCAD-Szenen {scope}, denen ein Vorschau- oder Blattbild fehlt, einen Auftrag anlegen?\n\n" +
                            "Die Bilder erzeugt das HiCAD-Plugin (im Leerlauf automatisch oder mit „Ableitungen erzeugen“). Es entsteht keine neue Version.",
                "PDM W+E – Vorschau nachholen", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            Status = "Abgebrochen.";
            return;
        }
        var jobs = await _client.RequestMissingPreviewsAsync(project?.Id);
        Status = jobs.Count == 0
            ? $"Alle HiCAD-Szenen {scope} haben ihre Bilder schon."
            : (jobs.Count == 1 ? "1 Vorschau-Auftrag" : $"{jobs.Count} Vorschau-Aufträge") + $" angelegt: {string.Join(", ", jobs.Select(j => j.FileName).Distinct().Take(5))}{(jobs.Count > 5 ? " …" : "")}. Das HiCAD-Plugin erzeugt sie.";
        await LoadDerivativesAsync(Selected?.Summary);
    });

    [RelayCommand(CanExecute = nameof(HasDerivative))]
    private Task OpenDerivativeAsync() => RunAsync("Öffne ...", async () =>
    {
        var d = SelectedDerivative!.Info;
        var dir = Path.Combine(Path.GetTempPath(), "PDM W+E", "Ableitungen", d.Id.ToString("N"));
        var path = Path.Combine(dir, d.FileName);
        if (!File.Exists(path)) await _client.DownloadBlobAsync(d.BlobHash, path);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        Status = $"Geöffnet: {d.FileName} ({(d.Current ? "aktuell" : "VERALTET")})";
    });

    [RelayCommand(CanExecute = nameof(HasDerivative))]
    private Task SaveDerivativeAsync() => RunAsync("Speichere ...", async () =>
    {
        var d = SelectedDerivative!.Info;
        var dialog = new SaveFileDialog { FileName = d.FileName, Title = $"{d.FileName} speichern unter" };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        await _client.DownloadBlobAsync(d.BlobHash, dialog.FileName);
        Status = $"{d.FileName} gespeichert: {dialog.FileName}";
    });

    private bool HasDerivative() => SelectedDerivative is not null;

    [RelayCommand]
    private void ShowJobs() => new JobsWindow(_client, ShowDocument) { Owner = Application.Current.MainWindow }.Show();

    [RelayCommand]
    private void ShowErpOutbox() => new ErpOutboxWindow(_client) { Owner = Application.Current.MainWindow }.Show();

    private async Task LoadDerivativesAsync(DocumentSummary? doc)
    {
        Derivatives.Clear();
        DocumentJobs.Clear();
        if (doc is null) return;
        var derivatives = await _client.GetDerivativesAsync(doc.Id);
        var jobs = await _client.GetJobsAsync(doc.Id, take: 50);
        var circulation = await _client.GetCirculationAsync(doc.Id);
        if (_detailDocId != doc.Id) return;
        Issues.Clear();
        foreach (var i in circulation.Issues) Issues.Add(new IssueRow(i));
        CirculationSummary = circulation.Summary;
        HasOutstanding = circulation.Issues.Any(i => i.Outstanding);
        foreach (var d in derivatives) Derivatives.Add(new DerivativeRow(d));
        foreach (var j in jobs) DocumentJobs.Add(new JobRow(j));
        PickPdf(doc, derivatives, jobs);
        PickModel(doc, derivatives, jobs);
        var open = jobs.Count(j => j.Status is JobStatus.Queued or JobStatus.Running);
        DerivativesHeader = $"Ableitungen & Umlauf ({derivatives.Count(d => d.Current)})" + (open > 0 ? $" · {open} offen" : "");
        if (open > 0) _jobPoll.Start(); else _jobPoll.Stop();
    }

    /// <summary>Solange Auftraege des gewaehlten Dokuments offen sind, alle 5 s nachsehen.</summary>
    private readonly System.Windows.Threading.DispatcherTimer _jobPoll = new() { Interval = TimeSpan.FromSeconds(5) };

    private bool _jobPollHooked;

    private void HookJobPoll()
    {
        if (_jobPollHooked) return;
        _jobPollHooked = true;
        _jobPoll.Tick += async (_, _) =>
        {
            try { await LoadDerivativesAsync(Selected?.Summary); }
            catch (Exception) { _jobPoll.Stop(); }
        };
    }

    // ------------------------------------------------------------------ Details und Bilder

    private int _loadToken;

    private async Task LoadDetailAsync(DocumentSummary? doc)
    {
        _detailDocId = doc?.Id;
        // Nur der zuletzt gestartete Ladevorgang darf die Anzeige fuellen (Auswahlwechsel und Aktualisierung
        // koennen sich ueberschneiden - sonst erscheinen Eintraege doppelt).
        var token = ++_loadToken;
        NotifyCommands();
        if (doc is null)
        {
            ClearDetails();
            Preview = null;
            PreviewHint = "";
            DetailTitle = "Kein Dokument ausgewählt";
            CurrentDoc = null;
            return;
        }

        CurrentDoc = doc;
        DetailTitle = $"{doc.Number}  {doc.FileName}   ({StateTextConverter.Text(doc.State)}, Index {doc.Revision}, Version {doc.LatestVersion})"
                      + (doc.ProjectNumber is null ? "" : $"   · Projekt {doc.ProjectNumber}");
        try
        {
            var detailTask = _client.GetDocumentAsync(doc.Id);
            var relationsTask = _client.GetRelationsAsync(doc.Id);
            var auditTask = _client.GetAuditAsync(doc.Id);
            var fieldsTask = _client.GetFieldsAsync(doc.Id);
            var previewTask = LoadImageAsync(doc.Id, doc.PreviewHash);
            var sheetsTask = doc.Kind is DocumentKind.Drawing or DocumentKind.Scene ? _client.GetSheetsAsync(doc.Id) : Task.FromResult<IReadOnlyList<SheetInfo>>([]);
            var hasStructure = doc.Kind is DocumentKind.Assembly or DocumentKind.Scene;    // HiCAD-Szene: Teile der Szene (Entscheidung 15)
            var structureTask = hasStructure ? _client.GetStructureAsync(doc.Id) : Task.FromResult<IReadOnlyList<StructureNode>>([]);
            HookJobPoll();
            var detail = await detailTask;
            var relations = await relationsTask;
            var audit = await auditTask;
            var fields = await fieldsTask;
            var preview = await previewTask;
            var sheets = await sheetsTask;
            var structure = await structureTask;
            if (token != _loadToken) return;   // inzwischen neuer Ladevorgang gestartet

            ClearDetails();
            Preview = preview;
            PreviewHint = preview is null ? "Keine Vorschau vorhanden" : "";
            foreach (var v in detail.Versions) Versions.Add(v);
            var latest = detail.Versions.FirstOrDefault();
            _latestBlobHash = latest?.BlobHash;
            _latestSize = latest?.Size ?? 0;
            if (latest is not null)
            {
                foreach (var p in latest.Properties.OrderBy(p => p.Key)) Properties.Add(new PropertyRow(p.Key, p.Value));
            }
            ShowFields(fields);
            ShowRelations(relations);
            foreach (var s in sheets) Sheets.Add(new SheetRow(s));
            SelectedSheet = Sheets.FirstOrDefault();
            foreach (var a in audit) Audit.Add(a);
            foreach (var n in structure) Structure.Add(new StructureRow(n));
            StructureHeader = hasStructure ? $"Struktur ({structure.Count})" : "Struktur";
            if (hasStructure) await LoadBomAsync(doc);
            else BomHint = "Stücklisten gibt es für Baugruppen.";
            await LoadDerivativesAsync(doc);
            await LoadArticleAsync(doc);
        }
        catch (Exception ex)
        {
            if (token == _loadToken) Status = "Fehler beim Laden der Details: " + ex.Message;
        }
    }

    private void ClearDetails()
    {
        Versions.Clear(); Properties.Clear(); Fields.Clear(); Audit.Clear();
        Targets.Clear(); Sources.Clear(); ArticleLinks.Clear(); TargetsHeader = "Ziele"; SourcesHeader = "Quellen";
        Sheets.Clear(); SelectedSheet = null; Derivatives.Clear(); DocumentJobs.Clear();
        Issues.Clear(); CirculationSummary = null; HasOutstanding = false;
        ArticleDocuments.Clear(); ArticleDrawings.Clear(); ArticleUsage.Clear(); CurrentArticle = null; ArticleHint = "";
        Structure.Clear(); BomRows.Clear(); Bom = null; BomHint = ""; StructureHeader = "Struktur";
        ClearPdf();
        ClearModel();
        _jobPoll.Stop();
    }

    private async Task<ImageSource?> LoadImageAsync(Guid documentId, string? hash)
    {
        if (hash is null) return null;
        if (_imageCache.TryGetValue(hash, out var cached)) return cached;
        var image = Images.FromPng(await _client.GetPreviewAsync(documentId));
        _imageCache[hash] = image;
        return image;
    }

    private async Task LoadThumbnailsAsync(IReadOnlyList<DocumentRow> rows)
    {
        foreach (var row in rows.Where(r => r.Summary.PreviewHash is not null))
        {
            try { row.Thumbnail = await LoadImageAsync(row.Id, row.Summary.PreviewHash); }
            catch (Exception) { /* Miniatur ist optional */ }
        }
    }

    // ------------------------------------------------------------------ Hilfen

    private Task ForEachSelectedAsync(string done, Func<DocumentSummary, Task<DocumentSummary>> action) => RunAsync("Bitte warten ...", async () =>
    {
        var results = new List<DocumentSummary>();
        foreach (var d in _selection) results.Add(await action(d));
        await RefreshAfterChangeAsync(results);
        Status = $"{done}: {results.Count} Dokument(e).";
    });

    private async Task RefreshAfterChangeAsync(IReadOnlyList<DocumentSummary> changed)
    {
        // Zeilen bleiben, nur ihr Inhalt wird ersetzt - die Auswahl in der Tabelle bleibt dadurch erhalten.
        foreach (var c in changed)
        {
            var row = Documents.FirstOrDefault(r => r.Id == c.Id);
            if (row is not null) row.Summary = c;
        }
        var ids = _selection.Select(d => d.Id).ToHashSet();
        _selection = Documents.Where(r => ids.Contains(r.Id)).Select(r => r.Summary).ToList();
        await LoadDetailAsync(Selected?.Summary);
    }

    private async Task RunAsync(string busyText, Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        Status = busyText;
        try
        {
            await work();
        }
        catch (PdmClientException ex)
        {
            Status = "Abgelehnt: " + ex.Problem.Message;
            var details = ex.Problem.Details is { Count: > 0 } d ? "\n\n• " + string.Join("\n• ", d.Take(20)) : "";
            MessageBox.Show(ex.Problem.Message + details, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (HttpRequestException ex)
        {
            Status = "Server nicht erreichbar: " + ex.Message;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Status = "Fehler: " + ex.Message;
            MessageBox.Show(ex.Message, "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            NotifyCommands();
        }
    }

    private void NotifyCommands()
    {
        LockCommand.NotifyCanExecuteChanged();
        UnlockCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        RejectCommand.NotifyCanExecuteChanged();
        ReleaseCommand.NotifyCanExecuteChanged();
        ReviseCommand.NotifyCanExecuteChanged();
        ObsoleteCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        CreatePackageCommand.NotifyCanExecuteChanged();
        DownloadCommand.NotifyCanExecuteChanged();
        DeriveCommand.NotifyCanExecuteChanged();
        TransferFieldsCommand.NotifyCanExecuteChanged();
        RemoveFromCollectionCommand.NotifyCanExecuteChanged();
        BookmarkCommand.NotifyCanExecuteChanged();
    }

    // ------------------------------------------------------------------ Arbeitsbereich, Merkliste, Vorlagen (E13)

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task BookmarkAsync() => RunAsync("Merke vor ...", async () =>
    {
        var added = await _client.BookmarkAsync(_selection.Select(d => d.Id));
        await ReloadCollectionsAsync(SelectedCollection?.Id);
        Status = $"{added} Dokument(e) vorgemerkt (Reiter „Mappen“ → Merkliste)" + (added < _selection.Count ? $", {_selection.Count - added} waren schon drauf." : ".");
    });

    private bool HasSelection() => _selection.Count > 0;

    /// <summary>Auftragsordner des gewaehlten Projekts (aus den Arbeitsbereichen in client.json); Meldung, wenn er fehlt.</summary>
    private string? OrderFolderOrMessage()
    {
        var project = SelectedProject?.Project;
        if (project is null) { Status = "Bitte zuerst links ein Projekt wählen."; return null; }
        var folder = LocalWorkspace.FindOrderFolder(project.Number);
        if (folder is null)
        {
            MessageBox.Show($"Den Auftragsordner zu Projekt {project.Number} gibt es auf diesem Rechner nicht (gesucht in: {string.Join("; ", LocalWorkspace.Roots())}).",
                "PDM W+E", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        return folder;
    }

    [RelayCommand(CanExecute = nameof(HasProject))]
    private async Task ShowWorkspaceAsync()
    {
        if (OrderFolderOrMessage() is not { } folder) return;
        var window = new WorkspaceWindow(_client, folder) { Owner = Application.Current.MainWindow };
        window.ShowDialog();
        if (window.CheckedIn) await RunAsync("Aktualisiere ...", SearchCoreAsync);
    }

    /// <summary>Neue Datei aus Vorlage: naechste Projektnummer als Name (z. B. 25031_01.sza), in den Auftragsordner, einchecken, oeffnen.</summary>
    [RelayCommand(CanExecute = nameof(HasProject))]
    private Task NewFromTemplateAsync() => RunAsync("Neu aus Vorlage ...", async () =>
    {
        if (OrderFolderOrMessage() is not { } folder) return;
        var project = SelectedProject!.Project!;
        var dialog = new TemplateDialog(folder) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true || dialog.Chosen is not { } template) { Status = "Abgebrochen."; return; }
        var targetFolder = string.IsNullOrEmpty(dialog.SubFolder) ? folder : Path.Combine(folder, dialog.SubFolder);
        if (!Path.GetFullPath(targetFolder).StartsWith(folder, StringComparison.OrdinalIgnoreCase)) { Status = "Unterordner muss im Auftragsordner liegen."; return; }
        Directory.CreateDirectory(targetFolder);
        // 0.57.0: Zeichnungen neuer Projekte heissen wie ihre fortlaufende Zeichnungsnummer (ZNG-10001.idw)
        var numberKey = CadTemplates.NumberKey(project, template.Path);
        string target;
        do
        {
            var number = await _client.NextNumberAsync(numberKey);
            target = Path.Combine(targetFolder, number + Path.GetExtension(template.Path).ToLowerInvariant());
        } while (File.Exists(target));
        File.Copy(template.Path, target);
        File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly);
        var root = Path.GetDirectoryName(folder)!;
        var summary = await Task.Run(async () =>
        {
            var plan = WorkspaceCheckIn.Prepare(root, [target]);
            return await plan.Builder.ExecuteAsync(_client, $"Neu aus Vorlage „{template.Name}“");
        });
        await SearchCoreAsync();
        var created = summary.Result.Files.First();
        var row = Documents.FirstOrDefault(d => d.Id == created.DocumentId);
        if (row is not null) Selected = row;
        Status = $"{Path.GetFileName(target)} aus „{template.Name}“ angelegt und als {created.DocumentNumber} eingecheckt.";
        if (dialog.OpenAfter) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
    });

    // ------------------------------------------------------------------ Klassen, Ansichten, Mappen (E11)

    private async Task LoadClassesViewsAsync()
    {
        var classes = await _client.GetClassesAsync();
        _fieldDefinitions = await _client.GetFieldDefinitionsAsync();       // Bezeichnungen fuer die erweiterte Suche
        ClassOptions.Clear(); DocClassOptions.Clear();
        ClassOptions.Add(new FilterOption("Klasse: alle", null));
        DocClassOptions.Add(new FilterOption("(keine Klasse)", null));
        foreach (var c in classes.Where(c => c.Target == ClassTarget.Document))
        {
            ClassOptions.Add(new FilterOption(c.Name, c));
            DocClassOptions.Add(new FilterOption(c.Name, c));
        }
        _applyingFilters = true;
        StateFilter = StateOptions[0]; KindFilter = KindOptions[0]; ClassFilter = ClassOptions[0];
        _applyingFilters = false;
        await ReloadViewsAsync(null);
        await ReloadCollectionsAsync(null);
    }

    private async Task ReloadViewsAsync(Guid? select)
    {
        var views = await _client.GetViewsAsync();
        _applyingFilters = true;
        ViewOptions.Clear();
        ViewOptions.Add(new FilterOption("(keine Ansicht)", null));
        foreach (var v in views) ViewOptions.Add(new FilterOption(v.Shared ? v.Name : v.Name + "  (persönlich)", v));
        SelectedView = ViewOptions.FirstOrDefault(o => (o.Value as ViewInfo)?.Id == select) ?? ViewOptions[0];
        _applyingFilters = false;
    }

    private bool _loadingCollections;

    private async Task ReloadCollectionsAsync(Guid? select)
    {
        var list = await _client.GetCollectionsAsync();
        _loadingCollections = true;
        Collections.Clear();
        foreach (var c in list) Collections.Add(c);
        SelectedCollection = Collections.FirstOrDefault(c => c.Id == select);
        _loadingCollections = false;
    }

    partial void OnStateFilterChanged(FilterOption? value) => FilterChanged();
    partial void OnKindFilterChanged(FilterOption? value) => FilterChanged();
    partial void OnClassFilterChanged(FilterOption? value) => FilterChanged();
    partial void OnLockedOnlyChanged(bool value) => FilterChanged();

    private void FilterChanged()
    {
        if (!_applyingFilters) SearchCommand.Execute(null);
    }

    /// <summary>Ansicht gewaehlt: Suche, Filter, Projekt und Spalten uebernehmen.</summary>
    partial void OnSelectedViewChanged(FilterOption? value)
    {
        if (_applyingFilters) return;
        var v = value?.Value as ViewInfo;
        _applyingFilters = true;
        Query = v?.Query ?? "";
        StateFilter = StateOptions.FirstOrDefault(o => Equals(o.Value, v?.State)) ?? StateOptions[0];
        KindFilter = KindOptions.FirstOrDefault(o => Equals(o.Value, v?.Kind)) ?? KindOptions[0];
        ClassFilter = ClassOptions.FirstOrDefault(o => (o.Value as ClassInfo)?.Id == v?.ClassId) ?? ClassOptions[0];
        LockedOnly = v?.LockedOnly ?? false;
        HiddenColumns = v?.HiddenColumns ?? [];
        Advanced = v?.Advanced;
        _suppressProjectSearch = true;
        SelectedProject = Projects.FirstOrDefault(p => p.Project?.Id == v?.ProjectId) ?? Projects.FirstOrDefault();
        _suppressProjectSearch = false;
        _applyingFilters = false;
        SearchCommand.Execute(null);
    }

    /// <summary>Aktuelle Suche, Filter, Projekt und Spalten als Ansicht speichern (fuer alle nur als Admin).</summary>
    [RelayCommand]
    private Task SaveViewAsync() => RunAsync("Speichere Ansicht ...", async () =>
    {
        var existing = SelectedView?.Value as ViewInfo;
        var dialog = new NameDialog("Ansicht speichern",
            "Speichert Suchtext, Status, Art, Klasse, „nur ausgecheckt“, die erweiterte Suche, das gewählte Projekt und die ausgeblendeten Spalten.",
            IsAdmin() ? "für alle sichtbar" : "für alle sichtbar (nur Admin)", existing?.Shared ?? false, IsAdmin(), false, existing?.Name)
            { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        var sameName = existing is not null && string.Equals(existing.Name, dialog.NameText, StringComparison.CurrentCultureIgnoreCase);
        var saved = await _client.SaveViewAsync(new ViewSaveRequest(sameName ? existing!.Id : null, dialog.NameText, dialog.Shared,
            string.IsNullOrWhiteSpace(Query) ? null : Query, StateFilter?.Value as LifecycleState?, KindFilter?.Value as DocumentKind?,
            (ClassFilter?.Value as ClassInfo)?.Id, SelectedProject?.Project?.Id, LockedOnly, HiddenColumns.ToList(), Advanced));
        await ReloadViewsAsync(saved.Id);
        Status = $"Ansicht „{saved.Name}“ gespeichert" + (saved.Shared ? " (für alle)." : " (persönlich).");
    });

    [RelayCommand(CanExecute = nameof(HasView))]
    private Task DeleteViewAsync() => RunAsync("Lösche Ansicht ...", async () =>
    {
        var v = (ViewInfo)SelectedView!.Value!;
        if (MessageBox.Show($"Ansicht „{v.Name}“ löschen?", "PDM W+E", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await _client.DeleteViewAsync(v.Id);
        await ReloadViewsAsync(null);
        Status = $"Ansicht „{v.Name}“ gelöscht.";
    });

    private bool HasView() => SelectedView?.Value is ViewInfo;

    /// <summary>Spalte ein- bzw. ausblenden (aus dem Menue "Spalten").</summary>
    public void ToggleColumn(string header)
    {
        var set = HiddenColumns.ToList();
        if (!set.Remove(header)) set.Add(header);
        HiddenColumns = set;
    }

    // ---- Mappen

    partial void OnSelectedCollectionChanged(CollectionInfo? value)
    {
        if (!_loadingCollections && value is not null && SidebarTab == 2) SearchCommand.Execute(null);
    }

    partial void OnSidebarTabChanged(int value)
    {
        if (value == 0 && SelectedCollection is not null) { SelectedCollection = null; SearchCommand.Execute(null); }
    }

    [RelayCommand]
    private Task NewCollectionAsync() => RunAsync("Lege Mappe an ...", async () =>
    {
        var dialog = new NameDialog("Neue Mappe", "Eine Mappe sammelt Dokumente quer zu den Projekten, z. B. „Wiederholteile“ oder „Angebot Kunde X“.",
            "für alle sichtbar", true, true, true) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) { Status = "Abgebrochen."; return; }
        var c = await _client.SaveCollectionAsync(new CollectionSaveRequest(null, dialog.NameText, dialog.Description, dialog.Shared));
        if (_selection.Count > 0 && MessageBox.Show($"Die {_selection.Count} markierten Dokumente gleich in „{c.Name}“ legen?", "PDM W+E",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            await _client.AddToCollectionAsync(c.Id, _selection.Select(d => d.Id));
        }
        _loadingCollections = true;
        SidebarTab = 2;
        _loadingCollections = false;
        await ReloadCollectionsAsync(c.Id);
        await SearchCoreAsync();
        Status = $"Mappe „{c.Name}“ angelegt.";
    });

    [RelayCommand(CanExecute = nameof(HasCollection))]
    private Task DeleteCollectionAsync() => RunAsync("Lösche Mappe ...", async () =>
    {
        var c = SelectedCollection!;
        if (MessageBox.Show($"Mappe „{c.Name}“ löschen? Die Dokumente bleiben erhalten.", "PDM W+E", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await _client.DeleteCollectionAsync(c.Id);
        await ReloadCollectionsAsync(null);
        await SearchCoreAsync();
        Status = $"Mappe „{c.Name}“ gelöscht.";
    });

    private bool HasCollection() => SelectedCollection is not null;

    /// <summary>Markierte Dokumente in eine Mappe legen (aus dem Menue "Zur Mappe").</summary>
    public Task AddToCollectionAsync(CollectionInfo c) => RunAsync("Lege in Mappe ...", async () =>
    {
        var added = await _client.AddToCollectionAsync(c.Id, _selection.Select(d => d.Id));
        await ReloadCollectionsAsync(SelectedCollection?.Id);
        if (SidebarTab == 2 && SelectedCollection?.Id == c.Id) await SearchCoreAsync();
        Status = $"{added} Dokument(e) in „{c.Name}“ gelegt" + (added < _selection.Count ? $" ({_selection.Count - added} waren schon drin)." : ".");
    });

    [RelayCommand(CanExecute = nameof(CanRemoveFromCollection))]
    private Task RemoveFromCollectionAsync() => RunAsync("Entferne aus Mappe ...", async () =>
    {
        var c = SelectedCollection!;
        var removed = await _client.RemoveFromCollectionAsync(c.Id, _selection.Select(d => d.Id));
        await ReloadCollectionsAsync(c.Id);
        await SearchCoreAsync();
        Status = $"{removed} Dokument(e) aus „{c.Name}“ entfernt.";
    });

    private bool CanRemoveFromCollection() => SelectedCollection is not null && _selection.Count > 0;

    // ---- Klasse des Dokuments

    partial void OnDocClassChanged(FilterOption? value)
    {
        if (_loadingDocClass || CurrentDoc is not { } doc) return;
        var classId = (value?.Value as ClassInfo)?.Id;
        if (classId == doc.ClassId) return;
        _ = RunAsync("Setze Klasse ...", async () =>
        {
            await _client.SetDocumentClassAsync(doc.Id, classId);
            Status = $"{doc.Number}: Klasse {(classId is null ? "entfernt" : "„" + value!.Text + "“")}.";
            await SearchCoreAsync();
        });
    }

    // ------------------------------------------------------------------ Benutzer und ToDo (E12)

    private async Task LoadMeAsync()
    {
        Me = await _client.GetMeAsync();
        MeText = $"{Me.DisplayName} · {RoleText(Me.Roles)}";
        NotifyCommands();
    }

    private static string RoleText(PdmRole roles)
    {
        var names = new List<string>();
        if ((roles & PdmRole.Admin) != 0) names.Add("Admin");
        if ((roles & PdmRole.Designer) != 0) names.Add("Konstrukteur");
        if ((roles & PdmRole.Reviewer) != 0) names.Add("Prüfer");
        return names.Count == 0 ? "nur lesen" : string.Join(", ", names);
    }

    private async Task ReloadTasksAsync()
    {
        try
        {
            var tasks = await _client.GetTasksAsync();
            var keep = SelectedTask?.Info.Id;
            Tasks.Clear();
            foreach (var t in tasks) Tasks.Add(new TaskRow(t));
            SelectedTask = Tasks.FirstOrDefault(t => t.Info.Id == keep);
            TaskCount = tasks.Count;
            HasTasks = tasks.Count > 0;
            TodoHeader = tasks.Count == 0 ? "ToDo" : $"ToDo ({tasks.Count})";
        }
        catch (Exception) { /* ToDo ist Zusatz, darf den Explorer nicht stoeren */ }
    }

    /// <summary>Benachrichtigung: jede Minute den Zaehler pruefen; neue Aufgaben werden geladen und gemeldet.</summary>
    private readonly System.Windows.Threading.DispatcherTimer _taskPoll = new() { Interval = TimeSpan.FromMinutes(1) };

    private void StartTaskPoll()
    {
        if (_taskPoll.IsEnabled) return;
        _taskPoll.Tick += async (_, _) =>
        {
            try
            {
                var count = await _client.GetTaskCountAsync();
                if (count == TaskCount) return;
                var more = count > TaskCount;
                await ReloadTasksAsync();
                if (more) Status = $"Neue Aufgabe in der ToDo-Liste ({count} offen).";
            }
            catch (Exception) { }
        };
        _taskPoll.Start();
    }

    /// <summary>Aufgabe gewaehlt: ihre Dokumente in der Liste zeigen (zum Pruefen bzw. Ueberarbeiten).</summary>
    partial void OnSelectedTaskChanged(TaskRow? value)
    {
        if (value is null) return;
        Documents.Clear();
        foreach (var d in value.Info.Documents) Documents.Add(new DocumentRow(d));
        Selected = Documents.FirstOrDefault();
        Status = $"{value.KindText}: {value.Info.Title}" + (value.Info.Comment is { } c ? $" – {c}" : "");
        _ = LoadThumbnailsAsync(Documents.ToList());
    }

    [RelayCommand]
    private void ShowTodo() => SidebarTab = 1;

    [RelayCommand(CanExecute = nameof(HasTask))]
    private Task CompleteTaskAsync() => RunAsync("Erledige Aufgabe ...", async () =>
    {
        var task = SelectedTask!.Info;
        if (MessageBox.Show($"Aufgabe „{task.Title}“ als erledigt markieren?", "PDM W+E", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await _client.CompleteTaskAsync(task.Id);
        await ReloadTasksAsync();
        Status = $"Aufgabe erledigt: {task.Title}";
    });

    private bool HasTask() => SelectedTask is not null;

    [RelayCommand(CanExecute = nameof(IsAdmin))]
    private Task ShowUsersAsync() => RunAsync("Lade Benutzer ...", async () =>
    {
        var window = new UsersWindow(_client, await _client.GetUsersAsync()) { Owner = Application.Current.MainWindow };
        window.ShowDialog();
        await LoadMeAsync();
        Status = "Benutzer und Rollen aktualisiert.";
    });

    private bool IsAdmin() => Me is { } m && m.Active && (m.Roles & PdmRole.Admin) != 0;

    // ------------------------------------------------------------------ Felder uebertragen (E6)

    /// <summary>
    /// PDM-Felder der markierten Dokumente in die Dateien im Auftragsordner schreiben und neu einchecken. Vorher zeigt ein
    /// Dialog genau, was wohin geschrieben wird und was ausgelassen wird.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanTransfer))]
    private Task TransferFieldsAsync() => RunAsync("Prüfe Felder ...", async () =>
    {
        var plans = await _client.GetTransferPlanAsync(_selection.Select(d => d.Id));
        var todo = plans.Where(p => p.Allowed && p.Values.Count > 0).ToList();
        var text = new System.Text.StringBuilder();
        foreach (var p in todo)
        {
            text.AppendLine($"{p.Number}  {p.FileName}");
            foreach (var v in p.Values) text.AppendLine($"     {v.Label}: „{v.FileValue ?? "–"}“ → „{v.Value}“");
        }
        var skipped = plans.Where(p => !p.Allowed || p.Values.Count == 0).ToList();
        if (skipped.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Nicht übertragen:");
            foreach (var p in skipped) text.AppendLine($"     {p.Number} {p.FileName}: {(p.Allowed ? "bereits aktuell" : p.Reason)}");
        }
        if (todo.Count == 0)
        {
            MessageBox.Show(text.ToString(), "PDM W+E – Felder übertragen", MessageBoxButton.OK, MessageBoxImage.Information);
            Status = "Nichts zu übertragen.";
            return;
        }
        text.AppendLine();
        text.AppendLine("Die Werte werden in die Dateien im Auftragsordner geschrieben und als neue Version eingecheckt. Dateien bitte vorher in Inventor schließen.");
        if (MessageBox.Show(text.ToString(), "PDM W+E – Felder übertragen", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            Status = "Abgebrochen.";
            return;
        }
        var progress = new Progress<string>(m => Status = m);
        var result = await Task.Run(() => FieldTransfer.RunAsync(_client, todo, progress: progress));
        var failed = result.Outcomes.Where(o => !o.Written).ToList();
        Status = $"{result.Written} Datei(en) übertragen" + (result.CheckIn is { } c ? $", {c.NewVersions} neue Version(en) eingecheckt" : "")
                 + (failed.Count > 0 ? $", {failed.Count} ausgelassen." : ".");
        if (failed.Count > 0)
        {
            MessageBox.Show(string.Join(Environment.NewLine, failed.Select(f => $"{f.Number} {f.FileName}: {f.Message}")),
                "PDM W+E – nicht übertragen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        await SearchCoreAsync();
        await LoadDetailAsync(Selected?.Summary);
    });

    private bool CanTransfer() => _selection.Count > 0 && !IsBusy;
}
