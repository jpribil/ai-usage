using AIUsageMonitor.Core;

namespace AIUsageMonitor.UI;

internal sealed class RouterKeysDialog : Form
{
    private readonly TextBox _openRouterBox;
    private readonly TextBox _nanoGptBox;
    private readonly TextBox _veniceBox;

    private RouterKeysDialog(AppSettings settings)
    {
        Text = Localizer.Text(settings, "routerDialogTitle");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(460, 252);

        _openRouterBox = AddKeyField(Localizer.Text(settings, "openRouterKey"), settings.OpenRouterApiKey, 14);
        _nanoGptBox = AddKeyField(Localizer.Text(settings, "nanoGptKey"), settings.NanoGptApiKey, 76);
        _veniceBox = AddKeyField(Localizer.Text(settings, "veniceKey"), settings.VeniceApiKey, 138);
        var save = new Button { Text = Localizer.Text(settings, "save"), DialogResult = DialogResult.OK, Location = new Point(290, 210), Size = new Size(75, 26) };
        var cancel = new Button { Text = Localizer.Text(settings, "cancel"), DialogResult = DialogResult.Cancel, Location = new Point(371, 210), Size = new Size(75, 26) };

        Controls.AddRange([save, cancel]);
        AcceptButton = save;
        CancelButton = cancel;
        Shown += (_, _) => _openRouterBox.Focus();
    }

    private TextBox AddKeyField(string label, string? value, int top)
    {
        var keyLabel = new Label { Text = label, AutoSize = true, Location = new Point(14, top) };
        var keyBox = new TextBox
        {
            Text = value ?? string.Empty,
            Location = new Point(14, top + 26),
            Size = new Size(432, 23),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            UseSystemPasswordChar = true
        };
        Controls.AddRange([keyLabel, keyBox]);
        return keyBox;
    }

    internal static (string OpenRouter, string NanoGpt, string Venice)? Prompt(IWin32Window owner, AppSettings settings)
    {
        using var dialog = new RouterKeysDialog(settings);
        return dialog.ShowDialog(owner) == DialogResult.OK
            ? (dialog._openRouterBox.Text.Trim(), dialog._nanoGptBox.Text.Trim(), dialog._veniceBox.Text.Trim())
            : null;
    }
}
