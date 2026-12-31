using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace SignPdf;

class MainForm : Form
{
    public MainForm(string? file)
    {
        using (Graphics graphics = CreateGraphics()) _scale = graphics.DpiX / Units.ScreenDpi;
        Font = new Font("Segoe UI", 9f);
        Text = Program.Title;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
        StartPosition = FormStartPosition.CenterScreen;
        Rectangle wa = Screen.PrimaryScreen!.WorkingArea;
        Size = new Size(Math.Min(S(1100), wa.Width), Math.Min(S(900), wa.Height));
        MinimumSize = new Size(S(560), S(400));
        KeyPreview = true;
        AllowDrop = true;

        _view = new PdfView(Units.ScreenDpi * _scale)
        {
            Dock = DockStyle.Fill
        };
        _view.Changed += (_, _) => UpdateState();
        _view.ViewChanged += (_, _) => UpdateState();
        _view.ArmedChanged += (_, _) =>
        {
            SyncList();
            UpdateState();
        };

        Panel side = BuildSidePanel();
        BuildToolbar();
        Controls.Add(_view);
        Controls.Add(side);
        Controls.Add(_bar);

        DragEnter += OnDragEnterFile;
        DragDrop += OnDropFile;

        ReloadLibrary(null);
        UpdateState();
        Shown += (_, _) => OnFirstShown(file);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!ConfirmDiscard()) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        switch (key)
        {
            case Keys.Control | Keys.O: OpenDialog(); return true;
            case Keys.Control | Keys.S: SaveSame(); return true;
            case Keys.Control | Keys.Shift | Keys.S: SaveAs(); return true;
            case Keys.Control | Keys.Z: _view.UndoLast(); return true;
            case Keys.Control | Keys.V: PasteFile(); return true;
            case Keys.Control | Keys.D0: _view.FitWidth(); return true;
            case Keys.Delete: _view.DeleteSelected(); return true;
            case Keys.Escape: _view.Cancel(); return true;
            case Keys.PageDown: _view.GoToPage(_view.CurrentPage + 1); return true;
            case Keys.PageUp: _view.GoToPage(_view.CurrentPage - 1); return true;
            case Keys.Home: _view.GoToPage(0); return true;
            case Keys.End: _view.GoToPage(_view.PageCount - 1); return true;
            case Keys.Left:
            case Keys.Right:
            case Keys.Up:
            case Keys.Down:
                if (_view.Nudge(key)) return true;
                break;
        }
        if (key is >= Keys.D1 and <= Keys.D9)
        {
            Arm(key - Keys.D1);
            return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    private readonly Library _library = new();
    private readonly PdfView _view;
    private readonly ListBox _list = new();
    private readonly ToolStrip _bar = new();
    private readonly ToolStripLabel _pageLabel = new();
    private readonly ToolStripDropDownButton _dpiButton = new();
    private readonly Label _hint = new();
    private readonly float _scale;           // масштаб DPI

    private ToolStripButton _saveButton, _saveAsButton;
    private PdfDoc? _doc;
    private string? _path, _password;
    private bool _syncing;

    private int S(int px) => (int)Math.Round(px * _scale);

    // ---------- побудова вікна ----------

    /// <summary>Ліва панель — бібліотека підписів.</summary>
    private Panel BuildSidePanel()
    {
        var side = new Panel
        {
            Dock = DockStyle.Left,
            Width = S(210),
            BackColor = Color.White
        };

        _list.Dock = DockStyle.Fill;
        _list.BorderStyle = BorderStyle.None;
        _list.DrawMode = DrawMode.OwnerDrawFixed;
        _list.ItemHeight = S(92);
        _list.IntegralHeight = false;
        _list.DrawItem += DrawItem;
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncing) Arm(_list.SelectedIndex);
        };
        _list.MouseDown += ListMouseDown;

        var add = new Button
        {
            Text = "+ Додати підпис…",
            Dock = DockStyle.Bottom,
            Height = S(38),
            FlatStyle = FlatStyle.System
        };
        add.Click += (_, _) => AddDialog();

        _hint.Dock = DockStyle.Bottom;
        _hint.Height = S(100);
        _hint.Padding = new Padding(S(8), S(6), S(8), S(4));
        _hint.ForeColor = Color.DimGray;

        side.Controls.Add(_list);
        side.Controls.Add(_hint);
        side.Controls.Add(add);
        return side;
    }

    [MemberNotNull(nameof(_saveButton), nameof(_saveAsButton))]
    private void BuildToolbar()
    {
        _bar.GripStyle = ToolStripGripStyle.Hidden;
        _bar.Padding = new Padding(S(4), S(3), S(4), S(3));
        _bar.ImageScalingSize = new Size(S(16), S(16));
        Button("Відкрити", "Ctrl+O", (_, _) => OpenDialog());
        _saveButton = Button("Зберегти", "Ctrl+S — перезаписати цей самий файл", (_, _) => SaveSame());
        _saveButton.Font = new Font(Font, FontStyle.Bold);
        _saveAsButton = Button("Зберегти як…", "Ctrl+Shift+S", (_, _) => SaveAs());
        _bar.Items.Add(new ToolStripSeparator());
        Button(" − ", "Зменшити (Ctrl+колесо)", (_, _) => _view.ZoomBy(1 / 1.2f));
        Button(" + ", "Збільшити (Ctrl+колесо)", (_, _) => _view.ZoomBy(1.2f));
        Button("По ширині", "Ctrl+0", (_, _) => _view.FitWidth());
        _bar.Items.Add(new ToolStripSeparator());
        _bar.Items.Add(_pageLabel);
        _bar.Items.Add(new ToolStripSeparator());
        FillDpiMenu();
        _bar.Items.Add(_dpiButton);
        _bar.Items.Add(new ToolStripSeparator());
        _bar.Items.Add(CreateRasterOption());
        _bar.Items.Add(CreateSettingsMenu());
    }

    private void FillDpiMenu()
    {
        _dpiButton.DisplayStyle = ToolStripItemDisplayStyle.Text;
        foreach (int dpi in new[] { 150, 200, 300, 600, 0 })
        {
            var item = new ToolStripMenuItem(dpi == 0 ? "Без зменшення (найбільший файл)" : $"{dpi} dpi")
            {
                Tag = dpi
            };
            item.Click += (_, _) =>
            {
                Library.Dpi = dpi;
                UpdateState();
            };
            _dpiButton.DropDownItems.Add(item);
        }
        _dpiButton.DropDownOpening += (_, _) =>
        {
            foreach (ToolStripMenuItem option in _dpiButton.DropDownItems) option.Checked = (int)option.Tag! == Library.Dpi;
        };
    }

    private ToolStripControlHost CreateRasterOption()
    {
        var raster = new CheckBox
        {
            Text = "Сторінку в зображення",
            AutoSize = true,
            BackColor = Color.Transparent,
            Checked = Library.Rasterize
        };
        raster.CheckedChanged += (_, _) =>
        {
            Library.Rasterize = raster.Checked;
            _view.Focus();
        };
        return new ToolStripControlHost(raster)
        {
            ToolTipText = "Під час збереження кожна підписана сторінка стане суцільним зображенням:\n"
                + "підпис не можна витягти окремою картинкою, але й текст сторінки вже не виділити."
        };
    }

    private ToolStripDropDownButton CreateSettingsMenu()
    {
        var menu = new ToolStripDropDownButton("Налаштування")
        {
            Alignment = ToolStripItemAlignment.Right
        };
        var shellItem = new ToolStripMenuItem("Пункт «Підписати PDF» у меню правого кліку");
        shellItem.Click += (_, _) => ToggleShell();
        menu.DropDownItems.Add(shellItem);
        menu.DropDownItems.Add("Відкрити папку з підписами", null, (_, _) => Process.Start(new ProcessStartInfo(Library.Folder) { UseShellExecute = true }));
        menu.DropDownOpening += (_, _) => shellItem.Checked = Shell.IsRegistered;
        return menu;
    }

    private ToolStripButton Button(string text, string tip, EventHandler click)
    {
        var button = new ToolStripButton(text)
        {
            ToolTipText = tip,
            DisplayStyle = ToolStripItemDisplayStyle.Text
        };
        button.Click += click;
        _bar.Items.Add(button);
        return button;
    }

    private void OnFirstShown(string? file)
    {
        if (file != null) OpenFile(file);
        _view.Focus();
        Shell.FixPathIfMoved();
        if (Settings.Get("app.asked", "") == "")
        {
            Settings.Set("app.asked", "1");
            const string Question = "Додати пункт «Підписати PDF» у меню правого кліку на PDF-файлах?\n\n"
                + "Права адміністратора не потрібні. Вимкнути можна в «Налаштуваннях».";
            if (!Shell.IsRegistered && Ask(Question, MessageBoxButtons.YesNo) == DialogResult.Yes)
                ToggleShell();
        }
        _view.Focus();
    }

    // ---------- стан вікна ----------

    private void UpdateState()
    {
        bool dirty = _view.Stamps.Count > 0;
        _saveButton.Enabled = _saveAsButton.Enabled = _doc != null && dirty;
        _pageLabel.Text = _doc == null ? "" : $"Сторінка {_view.CurrentPage + 1} з {_view.PageCount}   ·   {_view.ZoomPercent}%";
        UpdateDpi();
        Text = _path == null ? Program.Title : $"{(dirty ? "● " : "")}{Path.GetFileName(_path)} — {Program.Title}";
        string text;
        if (_library.Items.Count == 0) text = "Додайте PNG зі своїм підписом — він збережеться в бібліотеці.";
        else if (_doc == null) text = "Відкрийте PDF.";
        else if (_view.Armed != null)
            text = "Клацніть на місце підпису.\n"
                + "Shift+колесо — розмір, Ctrl+Shift+колесо — поворот, Ctrl+клік — кілька разів, Esc — скасувати.";
        else if (dirty) text = "Тягніть, щоб посунути; квадратик — розмір, кружечок — поворот; Del — прибрати.\nCtrl+S — зберегти.";
        else text = "Оберіть підпис і клацніть на сторінці. Клавіші 1–9 — швидкий вибір.";
        if (_hint.Text != text) _hint.Text = text;
    }

    /// <summary>«457 → 200» — підпис буде зменшено; «120» — оригінал і так не щільніший за обране.</summary>
    private void UpdateDpi()
    {
        int target = Library.Dpi, source = _view.ActiveSourceDpi;
        string text, tip;
        if (source == 0)
        {
            text = target == 0 ? "DPI підпису: без зменшення" : $"DPI підпису: до {target}";
            tip = "Якість, з якою підписи вставляються в PDF";
        }
        else if (target == 0 || source <= target)
        {
            text = $"DPI підпису: {source}";
            tip = "Підпис буде вставлено без зменшення";
        }
        else
        {
            text = $"DPI підпису: {source} → {target}";
            tip = $"Оригінал за такого розміру має {source} dpi, у PDF буде {target}";
        }
        if (_dpiButton.Text != text) _dpiButton.Text = text;
        _dpiButton.ToolTipText = tip;
    }

    private void Error(string text) => MessageBox.Show(this, text, Program.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    private DialogResult Ask(string text, MessageBoxButtons buttons) => MessageBox.Show(this, text, Program.Title, buttons, MessageBoxIcon.Question);

    // ---------- документ ----------

    private void OpenDialog()
    {
        using var dialog = new OpenFileDialog();
        dialog.Filter = "PDF|*.pdf";
        dialog.InitialDirectory = Settings.Dir("pdf");
        if (dialog.ShowDialog(this) == DialogResult.OK) OpenFile(dialog.FileName);
    }

    private void OpenFile(string file)
    {
        if (!ConfirmDiscard()) return;
        try
        {
            file = Path.GetFullPath(file);
            byte[] data = File.ReadAllBytes(file);
            string? pwd = null;
            PdfDoc? document = null;
            while (document == null)
            {
                try { document = new PdfDoc(data, pwd); }
                catch (PdfPasswordException)
                {
                    pwd = Prompt.Show(this, pwd == null ? "PDF захищено паролем:" : "Пароль не підійшов, спробуйте ще:", "", true);
                    if (pwd == null) return;
                }
            }
            _path = file;
            _password = pwd;
            Show(document, false);
            Settings.Set("dir.pdf", Path.GetDirectoryName(file));
        }
        catch (Exception ex) { Error($"Не вдалося відкрити файл.\n\n{ex.Message}"); }
    }

    private void Show(PdfDoc document, bool keep)
    {
        PdfDoc? old = _doc;
        _doc = document;
        _view.SetDocument(document, keep);
        old?.Dispose();
        UpdateState();
    }

    private bool SaveSame()
    {
        if (_doc == null || _path == null || _view.Stamps.Count == 0) return false;
        if (Library.Rasterize && Settings.Get("app.rasterwarned", "") == "")
        {
            const string Question = "Увімкнено «Сторінку в зображення», а файл буде перезаписано. "
                + "Текст підписаних сторінок уже не можна буде виділити чи знайти, і повернути його з цього файлу не вийде.\n\n"
                + "Щоб зберегти оригінал, натисніть «Ні» та виберіть «Зберегти як…».\n\n"
                + "Перезаписати? (Більше не питатиму.)";
            if (Ask(Question, MessageBoxButtons.YesNo) != DialogResult.Yes) return false;
            Settings.Set("app.rasterwarned", "1");
        }
        return SaveTo(_doc, _path);
    }

    private bool SaveAs()
    {
        if (_doc == null || _view.Stamps.Count == 0) return false;
        using var dialog = new SaveFileDialog();
        dialog.Filter = "PDF|*.pdf";
        dialog.InitialDirectory = Settings.Dir("save") != "" ? Settings.Dir("save") : Path.GetDirectoryName(_path);
        dialog.FileName = $"{Path.GetFileNameWithoutExtension(_path)} (підписано).pdf";
        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
        if (!SaveTo(_doc, dialog.FileName)) return false;
        Settings.Set("dir.save", Path.GetDirectoryName(dialog.FileName));
        return true;
    }

    private bool SaveTo(PdfDoc document, string target)
    {
        const string Question = "У цьому PDF вже є електронний підпис (КЕП/ЕЦП). Після додавання зображення він стане недійсним.\n\nУсе одно зберегти?";
        if (document.HasDigitalSignature && Ask(Question, MessageBoxButtons.YesNo) != DialogResult.Yes)
            return false;
        PdfDoc? check = null;
        try
        {
            Cursor.Current = Cursors.WaitCursor;
            byte[] data = document.SaveWithStamps(_view.Stamps, Library.RasterDpi);
            check = new PdfDoc(data, _password);     // відкриваємо результат ще до запису на диск
            SafeFile.Write(target, data);
        }
        catch (Exception ex)
        {
            check?.Dispose();
            Error("Не вдалося зберегти файл. Можливо, він відкритий в іншій програмі або доступний лише для читання — "
                + $"спробуйте «Зберегти як…».\n\n{ex.Message}");
            return false;
        }
        _path = target;
        Show(check, true);
        return true;
    }

    private bool ConfirmDiscard()
    {
        if (_view.Stamps.Count == 0) return true;
        DialogResult answer = Ask($"Зберегти підписаний файл «{Path.GetFileName(_path)}»?", MessageBoxButtons.YesNoCancel);
        return answer == DialogResult.No || (answer == DialogResult.Yes && SaveSame());
    }

    // ---------- бібліотека ----------

    private void ReloadLibrary(string? select)
    {
        _view.Armed = null;
        _library.Load();
        _syncing = true;
        _list.Items.Clear();
        foreach (Signature signature in _library.Items) _list.Items.Add(signature);
        _syncing = false;
        if (select != null && _doc != null)
            for (int i = 0; i < _library.Items.Count; i++) if (_library.Items[i].Path == select) _list.SelectedIndex = i;
        UpdateState();
    }

    private void Arm(int index)
    {
        if (index < 0 || index >= _library.Items.Count) return;
        if (_doc == null)
        {
            SyncList();
            return;
        }
        _view.Armed = _library.Items[index];
        _view.Focus();
    }

    private void SyncList()
    {
        _syncing = true;
        _list.SelectedIndex = _view.Armed == null ? -1 : _library.Items.IndexOf(_view.Armed);
        _syncing = false;
    }

    private void DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _library.Items.Count) return;
        Signature signature = _library.Items[e.Index];
        bool on = (e.State & DrawItemState.Selected) != 0;
        using (var brush = new SolidBrush(on ? Color.FromArgb(205, 228, 247) : Color.White)) e.Graphics.FillRectangle(brush, e.Bounds);
        Rectangle rect = Rectangle.Inflate(e.Bounds, -S(10), -S(8));
        var text = new Rectangle(rect.X, rect.Bottom - S(18), rect.Width, S(18));
        rect.Height -= S(22);
        float scale = Math.Min((float)rect.Width / signature.Image.Width, (float)rect.Height / signature.Image.Height);
        float width = signature.Image.Width * scale, height = signature.Image.Height * scale;
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(signature.Image, rect.X + (rect.Width - width) / 2, rect.Y + (rect.Height - height) / 2, width, height);
        string name = e.Index < 9 ? $"{e.Index + 1}.  {signature.Name}" : signature.Name;
        TextRenderer.DrawText(e.Graphics, name, Font, text, Color.FromArgb(50, 50, 50),
            TextFormatFlags.EndEllipsis | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        using var pen = new Pen(Color.Gainsboro);
        e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
    }

    private void ListMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right) return;
        int index = _list.IndexFromPoint(e.Location);
        if (index < 0 || index >= _library.Items.Count) return;
        Signature signature = _library.Items[index];
        var menu = new ContextMenuStrip();
        menu.Items.Add("Перейменувати…", null, (_, _) => Rename(signature));
        menu.Items.Add("Видалити з бібліотеки", null, (_, _) =>
        {
            if (Ask($"Видалити підпис «{signature.Name}» з бібліотеки?", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try { File.Delete(signature.Path); } catch (Exception ex) { Error(ex.Message); }
            Library.ForgetWidth(signature);
            ReloadLibrary(null);
        });
        menu.Show(_list, e.Location);
    }

    private void Rename(Signature signature)
    {
        string? name = Prompt.Show(this, "Нова назва:", signature.Name, false);
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == signature.Name) return;
        name = name.Trim();
        try
        {
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException("Назва містить недопустимі символи.");
            File.Move(signature.Path, Path.Combine(Library.Folder, $"{name}.png"));
            Library.ForgetWidth(signature);
            signature.Path = Path.Combine(Library.Folder, $"{name}.png");
            Library.SaveWidth(signature);
        }
        catch (Exception ex) { Error($"Не вдалося перейменувати.\n\n{ex.Message}"); }
        ReloadLibrary(null);
    }

    private void AddDialog()
    {
        using var dialog = new OpenFileDialog();
        dialog.Filter = "Зображення|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff";
        dialog.Multiselect = true;
        dialog.InitialDirectory = Settings.Dir("png");
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Settings.Set("dir.png", Path.GetDirectoryName(dialog.FileName));
        AddImages(dialog.FileNames);
    }

    private void AddImages(IEnumerable<string> files)
    {
        string? last = null;
        foreach (string file in files)
        {
            try
            {
                bool white = false;
                using (Bitmap bitmap = Library.ReadImage(file))
                    if (!Library.HasTransparency(bitmap))
                        white = Ask($"«{Path.GetFileName(file)}» має непрозорий фон, він закриє текст під підписом.\n\nПрибрати білий фон?",
                            MessageBoxButtons.YesNo) == DialogResult.Yes;
                last = _library.Add(file, white);
            }
            catch (Exception ex) { Error($"Не вдалося додати «{Path.GetFileName(file)}».\n\n{ex.Message}"); }
        }
        if (last != null) ReloadLibrary(last);
    }

    // ---------- drag&drop, буфер ----------

    /// <summary>Приймає і звичайний шлях, і file:///… з адресного рядка браузера.</summary>
    private static string? ParsePath(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        text = text.Trim().Trim('"');
        if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)) text = uri.LocalPath;
        return text.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(text) ? text : null;
    }

    private static string[] DroppedFiles(IDataObject? data)
    {
        if (data == null) return [];
        if (data.GetDataPresent(DataFormats.FileDrop)) return data.GetData(DataFormats.FileDrop) as string[] ?? [];
        string? path = data.GetDataPresent(DataFormats.UnicodeText) ? ParsePath(data.GetData(DataFormats.UnicodeText) as string) : null;
        return path == null ? [] : [path];
    }

    private void OnDragEnterFile(object? sender, DragEventArgs e)
    {
        if (DroppedFiles(e.Data).Length == 0) return;
        e.Effect = (e.AllowedEffect & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;
    }

    private void OnDropFile(object? sender, DragEventArgs e)
    {
        string[] files = DroppedFiles(e.Data);
        BeginInvoke(() =>
        {
            var images = new List<string>();
            string? pdf = null;
            foreach (string file in files)
                if (file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) pdf = file;
                else if (File.Exists(file)) images.Add(file);
            if (images.Count > 0) AddImages(images);
            if (pdf != null) OpenFile(pdf);
        });
    }

    private void PasteFile()
    {
        string[] files = DroppedFiles(Clipboard.GetDataObject());
        if (files.Length > 0 && files[0].EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) OpenFile(files[0]);
    }

    private void ToggleShell()
    {
        try
        {
            if (Shell.IsRegistered) Shell.Unregister();
            else Shell.Register();
        }
        catch (Exception ex) { Error($"Не вдалося змінити меню правого кліку.\n\n{ex.Message}"); }
    }
}

/// <summary>Однорядковий діалог вводу.</summary>
static class Prompt
{
    public static string? Show(Form owner, string label, string value, bool secret)
    {
        using var form = new Form();
        using var box = new TextBox();
        using var ok = new Button();
        using var cancel = new Button();
        using var caption = new Label();
        form.AutoScaleDimensions = new SizeF(96, 96);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.Font = owner.Font;
        form.Text = Program.Title;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MinimizeBox = form.MaximizeBox = form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.CenterParent;
        form.ClientSize = new Size(360, 112);
        caption.Text = label;
        caption.SetBounds(12, 12, 336, 20);
        box.Text = value;
        box.SetBounds(12, 36, 336, 24);
        box.UseSystemPasswordChar = secret;
        ok.Text = "OK";
        ok.DialogResult = DialogResult.OK;
        ok.SetBounds(172, 72, 84, 28);
        cancel.Text = "Скасувати";
        cancel.DialogResult = DialogResult.Cancel;
        cancel.SetBounds(264, 72, 84, 28);
        form.Controls.AddRange([caption, box, ok, cancel]);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        return form.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}
