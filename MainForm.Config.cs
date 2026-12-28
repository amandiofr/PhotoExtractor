using OpenCvSharp;
using System.Windows.Forms;
using System.Drawing;
using System.Text.Json;

partial class MainForm
{
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.O)) { OnOpen(null, EventArgs.Empty); return true; }
        if (keyData == (Keys.Control | Keys.R) ||
            keyData == (Keys.Control | Keys.D0) ||
            keyData == (Keys.Control | Keys.Shift | Keys.D0) ||
            keyData == (Keys.Control | Keys.NumPad0))
        { viewZoom = 1f; viewPan = PointF.Empty; pictureBox.Invalidate(); return true; }
        if (keyData == Keys.F11 && image != null)
        {
            if (viewZoom < 140f) { viewZoom = 140f; viewPan = PointF.Empty; ClampPan(); }
            else                 { viewZoom = 1f;   viewPan = PointF.Empty; }
            pictureBox.Invalidate();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    void OnDragDrop(object? sender, DragEventArgs e)
    {
        var files = ((string[]?)e.Data?.GetData(DataFormats.FileDrop))
            ?.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".tiff" or ".tif")
            .ToArray();
        if (files == null || files.Length == 0) return;
        if (files.Length == 1) LoadImage(files[0]);
        else foreach (var f in files) AddImageAsTab(f);
        BeginInvoke(ReportOpenErrors); // en différé : une boîte de dialogue ici bloquerait l'Explorateur
    }

    void OnOpen(object? sender, EventArgs e)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose an album page",
            Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff"
        };
        if (dialog.ShowDialog() == DialogResult.OK) LoadImage(dialog.FileName);
        ReportOpenErrors();
    }

    // Pas de Cv2.ImRead : il refuse les noms hors page de codes Windows et les chemins de plus de 260 caractères
    Mat? ReadPage(string path)
    {
        string reason;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var data = new byte[file.Length];
            file.ReadExactly(data);
            var mat = data.Length > 0 ? Cv2.ImDecode(data, ImreadModes.Color) : new Mat();
            if (!mat.Empty()) return mat;
            mat.Dispose();
            reason = "not a readable image.";
        }
        catch (Exception ex)
        {
            reason = ex switch
            {
                FileNotFoundException or DirectoryNotFoundException => "the file no longer exists.",
                UnauthorizedAccessException => "access to the file is denied.",
                IOException { HResult: unchecked((int)0x80070020) } => "the file is in use by another program.",
                OpenCVException => "not a readable image.",
                _ => ex.Message
            };
        }
        openErrors.Add($"\"{Path.GetFileName(path)}\": {reason}");
        return null;
    }

    // Une seule boîte de dialogue pour toutes les pages refusées
    void ReportOpenErrors()
    {
        if (openErrors.Count == 0) return;
        const int max = 10;
        string list = string.Join("\n", openErrors.Take(max));
        if (openErrors.Count > max) list += $"\n… and {openErrors.Count - max} more";
        string title = openErrors.Count == 1 ? "This page could not be opened:" : $"{openErrors.Count} pages could not be opened:";
        openErrors.Clear();
        MessageBox.Show(this, $"{title}\n\n{list}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    void LoadImage(string path)
    {
        var mat = ReadPage(path);
        if (mat == null) return;
        image = mat;
        edges = null; houghLines = null;
        loadedImagePath = path;
        viewZoom = 1f; viewPan = PointF.Empty;
        doneCenters.Clear();
        extractOrientation = 0; orientationTouched = false;
        for (int i = 0; i < 4; i++) selectedBorders[i] = null;
        btnExtractManual.Enabled = false;
        btnRefine.Enabled = false;
        btnParallel.Enabled = false;
        SetActiveMode(0);
        btnClear.Enabled = true;
        foreach (var b in btnBorders) b.Enabled = true;
        labelStatus.Text = $"Image loaded: {Path.GetFileName(path)} ({image.Width}×{image.Height})";
        if (tabs.Count == 0) { tabs.Add(new ImageState()); activeTabIdx = 0; }
        else if (activeTabIdx < 0) activeTabIdx = 0;
        SaveStateToActiveTab();
        UpdateEdges();
        SaveConfig(path);
        RefreshTabPanel();
    }

    // Recentre la fenêtre sur un écran si sa barre de titre n'y est plus (écran débranché, ancienne config d'une fenêtre réduite)
    Rectangle OnScreen(Rectangle r)
    {
        if (r.Width < MinimumSize.Width || r.Height < MinimumSize.Height) r.Size = new System.Drawing.Size(1100, 750);
        const int grab = 100; // largeur de barre de titre à garder pour pouvoir attraper la fenêtre
        int caption = SystemInformation.CaptionHeight;
        foreach (var s in Screen.AllScreens)
        {
            var visible = Rectangle.Intersect(new Rectangle(r.X, r.Y, r.Width, caption), s.WorkingArea);
            if (visible.Width >= grab && visible.Height >= caption / 2) return r;
        }
        var near = Screen.AllScreens.FirstOrDefault(s => s.WorkingArea.IntersectsWith(r)) ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];
        var area = near.WorkingArea;
        int w = Math.Min(r.Width, area.Width), h = Math.Min(r.Height, area.Height);
        return new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    void LoadConfig()
    {
        if (!File.Exists(configPath)) { Width = 1100; Height = 750; return; }
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(configPath))!;
            StartPosition = FormStartPosition.Manual;
            Bounds = OnScreen(new Rectangle(cfg.WindowLeft, cfg.WindowTop, cfg.WindowWidth, cfg.WindowHeight));
            sliderBlur.Value = Math.Clamp(cfg.Blur, sliderBlur.Minimum, sliderBlur.Maximum);
            sliderLow.Value  = Math.Clamp(cfg.Low,  sliderLow.Minimum,  sliderLow.Maximum);
            sliderHigh.Value = Math.Clamp(cfg.High, sliderHigh.Minimum, sliderHigh.Maximum);
            checkEdges.Checked = cfg.ShowEdges;
            checkLines.Checked = cfg.ShowLines;
            sliderMinLen.Value = Math.Clamp(cfg.MinLen, sliderMinLen.Minimum, sliderMinLen.Maximum);
            sliderGap.Value    = Math.Clamp(cfg.MaxGap, sliderGap.Minimum,    sliderGap.Maximum);
            rbLOCR.Checked = cfg.UseLOCR;
            if (cfg.LocrStepChecked != null)
                for (int i = 0; i < Math.Min(locrStepChecks.Count, cfg.LocrStepChecked.Length); i++)
                    locrStepChecks[i].Checked = cfg.LocrStepChecked[i];
            var validPaths = (cfg.TabPaths ?? new[] { cfg.ImagePath })
                .Where(p => !string.IsNullOrEmpty(p) && File.Exists(p))
                .ToArray();
            if (validPaths.Length > 1)
            {
                foreach (var p in validPaths) AddImageAsTab(p);
                int target = Math.Clamp(cfg.ActiveTab, 0, Math.Max(0, tabs.Count - 1));
                if (target != activeTabIdx) SwitchToTab(target);
                tabScrollOffset = cfg.TabScrollOffset;
                RefreshTabPanel();
            }
            else if (validPaths.Length == 1) LoadImage(validPaths[0]);

            if (cfg.ViewZoom > 1f)
            {
                viewZoom = cfg.ViewZoom;
                viewPan  = new PointF(cfg.ViewPanX, cfg.ViewPanY);
                ClampPan();
                pictureBox.Invalidate();
            }
            showSettings = cfg.ShowSettings;
        }
        catch { Width = 1100; Height = 750; }
    }

    // Renvoie null si la config est écrite, sinon la raison de l'échec (aussi affichée dans la barre de statut)
    string? SaveConfig(string? imagePath = null)
    {
        SaveStateToActiveTab();
        string[] tabPaths = tabs.Count > 1
            ? tabs.Select(t => t.ImagePath ?? "").Where(p => p != "").ToArray()
            : Array.Empty<string>();
        string singlePath = imagePath
            ?? (tabs.Count > 0 ? (tabs[activeTabIdx >= 0 ? activeTabIdx : 0].ImagePath ?? "") : "")
            ?? (File.Exists(configPath) ? (JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(configPath))?.ImagePath ?? "") : "");
        int activeTab = tabs.Count > 1 ? Math.Max(0, activeTabIdx) : 0;
        // Réduite, la fenêtre est placée par Windows en -32000 : garder sa position d'avant
        var win = WindowState == FormWindowState.Minimized ? RestoreBounds : Bounds;
        var cfg = new AppConfig(singlePath, win.Left, win.Top, win.Width, win.Height,
                                sliderBlur.Value, sliderLow.Value, sliderHigh.Value,
                                checkEdges.Checked, checkLines.Checked,
                                sliderMinLen.Value, sliderGap.Value,
                                tabPaths, activeTab, rbLOCR.Checked,
                                locrStepChecks.Select(cb => cb.Checked).ToArray(),
                                viewZoom, viewPan.X, viewPan.Y,
                                showSettings, tabScrollOffset);
        try
        {
            File.WriteAllText(configPath,
                JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string reason = WriteErrorReason(ex, configPath);
            labelStatus.Text = $"Settings not saved ({Path.GetFileName(configPath)}): {reason}";
            return reason;
        }
    }

    void OnMainFormClosing(object? sender, FormClosingEventArgs e)
    {
        System.Threading.Interlocked.Increment(ref settingsAnimGen);
        // Pas de boîte de dialogue pendant l'arrêt de Windows
        if (SaveConfig() is string reason && e.CloseReason == CloseReason.UserClosing)
            MessageBox.Show(this, $"The settings were not saved.\n\n{reason}\n\nFile: {configPath}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
