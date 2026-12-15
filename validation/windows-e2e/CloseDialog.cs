using static E2EWin32;

internal sealed partial class Target
{
    private bool dialogCancelled;

    internal void ConfirmCloseWith(string winapp)
    {
        FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing)
                return;
            e.Cancel = true;
            using var prompt = new Form
            {
                Text = "Save changes?",
                StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                ClientSize = new(340, 95),
            };
            using var cancel = new Button
            {
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Location = new(210, 40),
            };
            using var save = new Button
            {
                Text = "Save",
                DialogResult = DialogResult.OK,
                Location = new(90, 40),
            };
            prompt.Controls.AddRange([save, cancel]);
            bool clicked = false;
            cancel.Click += (_, _) => clicked = true;
            prompt.Shown += async (_, _) => await CancelPrompt(prompt, new ShellControls(winapp));
            dialogCancelled = prompt.ShowDialog(this) == DialogResult.Cancel && clicked;
        };
    }

    private bool CanCancel(nint window, ShellNode item) =>
        item.IsInvokable && item.IsEnabled && item.InWindow(window) && IsActiveDialog(window);

    private bool IsActiveDialog(nint window) =>
        GetWindow(window, 4) == Handle
        && GetForegroundWindow() == window
        && InputDesktopName() == "Default"
        && Neutral();

    private async Task CancelPrompt(Form dialog, ShellControls controls)
    {
        try
        {
            nint window = dialog.Handle;
            var nodes = await controls.Read(window);
            var item = nodes.Single(n => n.Type == "Button" && n.Name == "Cancel");
            if (!CanCancel(window, item))
                return;
            await controls.Invoke(window, item);
            await ShellTrial.Until(() => !dialog.Visible, 1500);
        }
        catch (Exception)
        {
            dialogCancelled = false;
        }
        finally
        {
            if (!dialog.IsDisposed && dialog.Visible)
                dialog.Close();
        }
    }
}
