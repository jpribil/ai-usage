namespace AIUsageMonitor.UI;

internal sealed class ZaiApiKeyDialog : Form
{
    private readonly TextBox _keyBox;

    private ZaiApiKeyDialog(string? apiKey, string title, string label, string saveText, string cancelText)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(420, 126);

        var keyLabel = new Label { Text = label, AutoSize = true, Location = new Point(14, 14) };
        _keyBox = new TextBox { Location = new Point(14, 40), Size = new Size(392, 23), UseSystemPasswordChar = true, Text = apiKey ?? string.Empty };
        var save = new Button { Text = saveText, DialogResult = DialogResult.OK, Location = new Point(230, 84), Size = new Size(84, 27) };
        var cancel = new Button { Text = cancelText, DialogResult = DialogResult.Cancel, Location = new Point(322, 84), Size = new Size(84, 27) };
        Controls.AddRange([keyLabel, _keyBox, save, cancel]);
        AcceptButton = save;
        CancelButton = cancel;
        Shown += (_, _) => _keyBox.Focus();
    }

    internal static string? Prompt(IWin32Window owner, string? apiKey, string title, string label, string saveText, string cancelText)
    {
        using var dialog = new ZaiApiKeyDialog(apiKey, title, label, saveText, cancelText);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog._keyBox.Text.Trim() : null;
    }
}
