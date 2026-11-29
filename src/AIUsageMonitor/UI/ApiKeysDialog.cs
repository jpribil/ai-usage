using System.Runtime.InteropServices;
using AIUsageMonitor.Core;

namespace AIUsageMonitor.UI;

internal sealed class ApiKeysDialog : Form
{
    private const int DialogWidth = 552;
    private const int UseImmersiveDarkMode = 20;

    private readonly AppSettings _settings;
    private readonly MainForm.Palette _palette;
    private readonly bool _dark;
    private readonly bool _highContrast = SystemInformation.HighContrast;
    private readonly Font _headingFont;
    private readonly TextBox _openRouter;
    private readonly TextBox _nanoGpt;
    private readonly TextBox _venice;
    private readonly TextBox _zai;

    private ApiKeysDialog(AppSettings settings, MainForm.Palette palette, bool dark, bool ownerVisible)
    {
        _settings = settings;
        _palette = palette;
        _dark = dark;
        _headingFont = new Font(Font.FontFamily, 11, FontStyle.Bold);

        Text = T("apiKeysTitle");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = ownerVisible ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = _highContrast ? SystemColors.Window : palette.WindowBackground;
        ForeColor = _highContrast ? SystemColors.WindowText : palette.PrimaryText;

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(DialogWidth, 0),
            Padding = new Padding(20)
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var routers = CreateSection(T("routers"));
        _openRouter = AddKeyField(routers, T("openRouterKey"), settings.OpenRouterApiKey);
        _nanoGpt = AddKeyField(routers, T("nanoGptKey"), settings.NanoGptApiKey);
        _venice = AddKeyField(routers, T("veniceKey"), settings.VeniceApiKey);
        content.Controls.Add(routers);

        var zai = CreateSection(T("zai"));
        _zai = AddKeyField(zai, T("apiKey"), settings.ZaiApiKey, T("zai"));
        content.Controls.Add(zai);

        var hint = CreateLabel(T("clearKeyHint"));
        hint.ForeColor = _highContrast ? SystemColors.WindowText : palette.MutedText;
        hint.Margin = new Padding(0, 2, 0, 14);
        content.Controls.Add(hint);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var reveal = new CheckBox
        {
            Text = T("showApiKeys"),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = Padding.Empty
        };
        reveal.CheckedChanged += (_, _) =>
        {
            foreach (var field in new[] { _openRouter, _nanoGpt, _venice, _zai })
            {
                field.UseSystemPasswordChar = !reveal.Checked;
            }
        };
        var save = CreateButton(T("save"), DialogResult.OK);
        var cancel = CreateButton(T("cancel"), DialogResult.Cancel);
        footer.Controls.Add(reveal, 0, 0);
        footer.Controls.Add(save, 1, 0);
        footer.Controls.Add(cancel, 2, 0);
        content.Controls.Add(footer);

        Controls.Add(content);
        ClientSize = content.GetPreferredSize(new Size(DialogWidth, 0));
        AcceptButton = save;
        CancelButton = cancel;
        ActiveControl = _openRouter;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_dark && !_highContrast && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            var useDarkMode = 1;
            _ = DwmSetWindowAttribute(Handle, UseImmersiveDarkMode, in useDarkMode, sizeof(int));
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _headingFont.Dispose();
    }

    private TableLayoutPanel CreateSection(string title)
    {
        var section = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(14, 12, 14, 12),
            Margin = new Padding(0, 0, 0, 12),
            BackColor = _highContrast ? SystemColors.Control : _palette.CardBackground,
            ForeColor = _highContrast ? SystemColors.ControlText : _palette.PrimaryText
        };
        section.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 172));
        section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var heading = CreateLabel(title);
        heading.Font = _headingFont;
        heading.Margin = new Padding(0, 0, 0, 8);
        section.Controls.Add(heading, 0, 0);
        section.SetColumnSpan(heading, 2);
        return section;
    }

    private TextBox AddKeyField(TableLayoutPanel section, string label, string? key, string? serviceName = null)
    {
        var row = section.RowCount++;
        var keyLabel = CreateLabel(label);
        keyLabel.Anchor = AnchorStyles.Left;
        keyLabel.Margin = new Padding(0, 4, 10, 4);
        var field = new TextBox
        {
            AccessibleName = serviceName is null ? label : $"{serviceName} – {label}",
            Text = key ?? string.Empty,
            UseSystemPasswordChar = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = _highContrast ? SystemColors.Window : _palette.Track,
            ForeColor = _highContrast ? SystemColors.WindowText : _palette.PrimaryText,
            Margin = new Padding(0, 4, 0, 4)
        };
        section.Controls.Add(keyLabel, 0, row);
        section.Controls.Add(field, 1, row);
        return field;
    }

    private static Label CreateLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        UseMnemonic = false
    };

    private Button CreateButton(string text, DialogResult result)
    {
        var button = new Button
        {
            Text = text,
            DialogResult = result,
            AutoSize = true,
            MinimumSize = new Size(88, 32),
            Margin = new Padding(8, 0, 0, 0)
        };
        if (_highContrast) return button;

        var primary = result == DialogResult.OK;
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? Color.FromArgb(0x25, 0x63, 0xEB) : _palette.CardBackground;
        button.ForeColor = primary ? Color.White : _palette.PrimaryText;
        button.FlatAppearance.BorderColor = primary ? button.BackColor : _palette.CardBorder;
        return button;
    }

    private string T(string key) => Localizer.Text(_settings, key);

    internal static (string OpenRouter, string NanoGpt, string Venice, string Zai)? Prompt(
        Form owner, AppSettings settings, MainForm.Palette palette, bool dark)
    {
        using var dialog = new ApiKeysDialog(settings, palette, dark, owner.Visible);
        return dialog.ShowDialog(owner) == DialogResult.OK
            ? (dialog._openRouter.Text.Trim(), dialog._nanoGpt.Text.Trim(), dialog._venice.Text.Trim(), dialog._zai.Text.Trim())
            : null;
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, in int value, int size);
}
