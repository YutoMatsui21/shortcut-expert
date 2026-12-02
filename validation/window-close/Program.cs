using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

// Consented, manual-only harness: launches the unmodified production helper.
// Writes fixed case IDs and aggregate results only, never helper stdout or window identity.
internal sealed class Panel : Form
{
    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint h, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint h, int id);

    private readonly ComboBox cases = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 340,
    };
    private readonly Label status = new()
    {
        AutoSize = false,
        Width = 620,
        Height = 100,
    };
    private readonly Button arm = new() { Text = "ARM (4 sec)", Width = 150 };
    private readonly Button finish = new() { Text = "FINISH / F8", Width = 150 };
    private readonly ListBox results = new() { Width = 620, Height = 190 };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly Process helper;
    private readonly string output;
    private Form? a,
        b;
    private Trial trial = casesByIndex[0];
    private int request,
        generation,
        countdown,
        seconds,
        mouse,
        key,
        switches,
        destroyedA,
        destroyedB;
    private bool active,
        cleaning,
        ready,
        done;
    private TaskCompletionSource? stopped;
    private Dictionary<string, int>? diagnostics;

    private enum CloseBehavior
    {
        Proceed,
        Confirm,
        Hide,
        CloseOther,
        RemoveTab,
    }

    private enum FinishReason
    {
        Manual,
        TrialTimeout,
        SessionTimeout,
    }

    private enum HelperCommand
    {
        Start,
        Stop,
        Shutdown,
    }

    private sealed record Trial(
        string Id,
        string Instruction,
        CloseBehavior Behavior = CloseBehavior.Proceed
    );

    private readonly record struct TrialStop(
        FinishReason Reason,
        bool Acknowledged,
        bool Terminated
    );

    private static readonly Trial[] casesByIndex =
    {
        new("mouse-close", "4秒待つ → このAウィンドウの右上の通常の×をクリック → Aが閉じたらF8。"),
        new(
            "key-close",
            "4秒待つ → このAウィンドウでAltを押しながらF4 → 両方離す → Aが閉じたらF8。"
        ),
        new(
            "cancel",
            "4秒待つ → A右上の通常の× → 確認で「いいえ/No」 → Aが残ったらF8。",
            CloseBehavior.Confirm
        ),
        new(
            "hide",
            "4秒待つ → A右上の通常の× → Aが非表示になったらF8。閉じる操作として1件記録されます。",
            CloseBehavior.Hide
        ),
        new(
            "other-destroy",
            "4秒待つ → A右上の通常の× → Bだけが閉じ、Aが残ったらF8。",
            CloseBehavior.CloseOther
        ),
        new(
            "program",
            "4秒待つ → 下のPROGRAM CLOSEをクリック（右上×は使わない） → Aが閉じたらF8。"
        ),
        new(
            "delay-confirm",
            "4秒待つ → A右上の通常の× → 確認で2秒以上待つ → 「はい/Yes」 → Aが閉じたらF8。",
            CloseBehavior.Confirm
        ),
        new(
            "tab-close",
            "4秒待つ → 下のTAB Xをクリック（右上×は使わない） → ボタンだけ消えたらF8。",
            CloseBehavior.RemoveTab
        ),
    };

    internal Panel(ValidationPaths paths)
    {
        output = paths.Output;
        BuildPanel();
        helper = CreateHelper(paths);
        StartHelper();
        ConnectPanelEvents();
    }

    private void BuildPanel()
    {
        Text = "W11 manual validation — F8 FINISH";
        Width = 680;
        Height = 480;
        StartPosition = FormStartPosition.Manual;
        Location = new(30, 40);
        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
        };
        Controls.Add(layout);
        cases.Items.AddRange(casesByIndex.Select(item => item.Id).ToArray());
        cases.SelectedIndex = 0;
        layout.Controls.Add(cases);
        layout.Controls.Add(arm);
        layout.Controls.Add(finish);
        layout.Controls.Add(status);
        layout.Controls.Add(results);
        status.Text =
            "Helper starting. Select case, ARM, wait 4 seconds, then operate A manually. F8 finishes.\nNo automatic input. Session stops after 15 minutes.";
    }

    private static Process CreateHelper(ValidationPaths paths)
    {
        return new Process
        {
            StartInfo = new(paths.Helper, "--close-validation-consented")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };
    }

    private void StartHelper()
    {
        _ = Handle;
        helper.OutputDataReceived += ReceiveHelperLine;
        helper.ErrorDataReceived += (_, _) => { };
        helper.Start();
        helper.BeginOutputReadLine();
        helper.BeginErrorReadLine();
    }

    private void ReceiveHelperLine(object sender, DataReceivedEventArgs args)
    {
        if (args.Data is not { } line)
            return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var value = doc.RootElement.Clone();
            BeginInvoke(() => Receive(value));
        }
        catch
        {
            BeginInvoke(() => status.Text = "Invalid helper message; trial unknown.");
        }
    }

    private void ConnectPanelEvents()
    {
        arm.Click += (_, _) => Arm();
        finish.Click += async (_, _) => await Finish();
        timer.Tick += async (_, _) => await Tick();
        Shown += (_, _) => RegisterFinishKey();
        FormClosing += (_, _) => Cleanup();
    }

    private void RegisterFinishKey()
    {
        if (!RegisterHotKey(Handle, 39, 0x4000, 0x77))
        {
            status.Text = "F8 unavailable; close panel and retry after freeing F8.";
            arm.Enabled = false;
        }
        timer.Start();
    }

    private async Task Tick()
    {
        if (++seconds >= 900)
        {
            await Finish(FinishReason.SessionTimeout);
            Close();
            return;
        }
        if (countdown > 0 && --countdown == 0)
        {
            StartTrial();
            return;
        }
        if (active && ++trialSeconds >= 30)
            await Finish(FinishReason.TrialTimeout);
    }

    private void StartTrial()
    {
        mouse = key = switches = destroyedA = destroyedB = 0;
        active = true;
        Send(HelperCommand.Start, ++generation);
        status.Text = "RUNNING: operate A. F8 FINISH within 30 seconds.";
    }

    private int trialSeconds;

    private void Send(HelperCommand command, int epoch = 0) =>
        helper.StandardInput.WriteLine(
            JsonSerializer.Serialize(
                new
                {
                    command = command.ToString().ToLowerInvariant(),
                    requestId = ++request,
                    generation = epoch,
                    protocolVersion = 2,
                }
            )
        );

    private void Receive(JsonElement value)
    {
        switch (value.GetProperty("type").GetString())
        {
            case "ready":
                ready = true;
                break;
            case "stopped":
                stopped?.TrySetResult();
                break;
            case "close-diagnostics":
                // Fixed enum keys with saturated counts, no input sequence or native identifiers.
                diagnostics = value.GetProperty("counts").Deserialize<Dictionary<string, int>>();
                break;
            case "fault":
                status.Text = "HELPER FAULT — trial unknown";
                active = false;
                arm.Enabled = false;
                break;
            case "candidate" when active:
                CountCandidate(value);
                break;
        }
    }

    private void CountCandidate(JsonElement value)
    {
        if (!value.TryGetProperty("evidence", out var evidence))
            return;
        string? kind = evidence.GetProperty("kind").GetString();
        string? origin = value.GetProperty("origin").GetString();
        if (kind == "independent-results")
        {
            foreach (var result in evidence.GetProperty("results").EnumerateArray())
                CountResult(result.GetProperty("kind").GetString(), origin);
            return;
        }
        CountResult(kind, origin);
    }

    private void CountResult(string? kind, string? origin)
    {
        switch (kind)
        {
            case "window-close" or "close" when origin == "mouse":
                mouse++;
                break;
            case "window-close" or "close" when origin == "key":
                key++;
                break;
            case "window-switch" or "switch":
                switches++;
                break;
        }
    }

    private bool CanArm() => ready && !active && countdown <= 0 && !done;

    private void Arm()
    {
        if (!CanArm())
            return;
        DisposeTargets();
        trial = casesByIndex[cases.SelectedIndex];
        trialSeconds = 0;
        diagnostics = null;
        CreateTargets();
        b!.Show();
        a!.Show();
        a.Activate();
        countdown = 4;
        arm.Enabled = false;
        cases.Enabled = false;
        status.Text =
            "COUNTDOWN 4 seconds: keep A active and release all input. Then follow A instructions.";
    }

    private void CreateTargets()
    {
        b = new Form
        {
            Text = "W11 B",
            Width = 430,
            Height = 280,
            StartPosition = FormStartPosition.Manual,
            Location = new(760, 390),
        };
        a = new Form
        {
            Text = "W11 A — " + trial.Id,
            Width = 560,
            Height = 320,
            StartPosition = FormStartPosition.Manual,
            Location = new(740, 50),
        };
        AddTrialControls(a);
        a.FormClosed += (_, _) =>
        {
            if (active)
                destroyedA++;
        };
        b.FormClosed += (_, _) =>
        {
            if (active)
                destroyedB++;
        };
    }

    private void AddTrialControls(Form target)
    {
        var instruction = new Label
        {
            Dock = DockStyle.Top,
            Height = 90,
            Text = trial.Instruction,
        };
        target.Controls.Add(instruction);
        var button = new Button
        {
            Text = trial.Behavior == CloseBehavior.RemoveTab ? "TAB X" : "PROGRAM CLOSE",
            Location = new(100, 120),
            Width = 180,
        };
        target.Controls.Add(button);
        button.Click += (_, _) =>
        {
            if (trial.Behavior == CloseBehavior.RemoveTab)
                button.Visible = false;
            else
                target.Close();
        };
        bool program = false;
        button.MouseDown += (_, _) => program = true;
        target.FormClosing += (_, e) => HandleTrialClose(e, program);
    }

    private bool ObservingClose => !cleaning && active;

    private void HandleTrialClose(FormClosingEventArgs e, bool program)
    {
        if (!ObservingClose || program)
            return;
        if (trial.Behavior == CloseBehavior.Confirm)
        {
            if (
                MessageBox.Show(a, "Close A?", "W11 confirmation", MessageBoxButtons.YesNo)
                != DialogResult.Yes
            )
                e.Cancel = true;
        }
        else if (trial.Behavior == CloseBehavior.Hide)
        {
            e.Cancel = true;
            a!.Hide();
        }
        else if (trial.Behavior == CloseBehavior.CloseOther)
        {
            e.Cancel = true;
            b?.Close();
        }
    }

    private void DisposeTargets()
    {
        cleaning = true;
        a?.Dispose();
        b?.Dispose();
        cleaning = false;
    }

    private async Task Finish(FinishReason reason = FinishReason.Manual)
    {
        if (countdown > 0 && !active)
        {
            CancelCountdown();
            return;
        }
        if (!active || done)
            return;
        done = true;
        stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Send(HelperCommand.Stop);
        bool acknowledged = await Task.WhenAny(stopped.Task, Task.Delay(3000)) == stopped.Task;
        bool terminated = !acknowledged && TerminateHelper();
        active = false;
        RecordTrial(new(reason, acknowledged, terminated));
        DisposeTargets();
        arm.Enabled = acknowledged;
        cases.Enabled = true;
        done = false;
    }

    private void CancelCountdown()
    {
        countdown = 0;
        arm.Enabled = true;
        cases.Enabled = true;
        status.Text = "開始前に取消しました。実入力の観測は開始していません。";
        DisposeTargets();
    }

    private bool TerminateHelper()
    {
        try
        {
            helper.Kill(true);
            return helper.WaitForExit(3000);
        }
        catch
        {
            return helper.HasExited;
        }
    }

    private void RecordTrial(TrialStop stop)
    {
        var record = new
        {
            kind = "trial",
            caseId = trial.Id,
            mouse,
            key,
            w01 = switches,
            destroyedA,
            destroyedB,
            stopped = stop.Acknowledged,
            terminated = stop.Terminated,
            finishReason = FinishLabel(stop.Reason),
            operationDisposition = "participant-confirmation-required",
            diagnostics,
            rawInputSaved = false,
        };
        File.AppendAllText(output, JsonSerializer.Serialize(record) + Environment.NewLine);
        results.Items.Add(
            $"{trial.Id}: mouse={mouse} key={key} W01={switches} A.destroy={destroyedA} B.destroy={destroyedB} stop={stop.Acknowledged}"
        );
        status.Text =
            stop.Acknowledged
                ? "停止確認済み。次のケースを選んでARM。操作できたかどうかは別途確認します。"
            : stop.Terminated ? "停止応答なし。helperを強制終了しました。この試行は未確証です。"
            : "停止を確認できません。このパネルを閉じ、状況を報告してください。";
    }

    private static string FinishLabel(FinishReason reason) =>
        reason switch
        {
            FinishReason.SessionTimeout => "session-timeout",
            FinishReason.TrialTimeout => "trial-timeout",
            _ => "manual-finish",
        };

    private void Cleanup()
    {
        timer.Stop();
        UnregisterHotKey(Handle, 39);
        active = false;
        cleaning = true;
        a?.Dispose();
        b?.Dispose();
        try
        {
            Send(HelperCommand.Shutdown);
            if (!helper.WaitForExit(3000))
                helper.Kill(true);
        }
        catch { }
        helper.Dispose();
        timer.Dispose();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312 && m.WParam == 39)
            _ = Finish();
        base.WndProc(ref m);
    }
}

internal sealed record ValidationPaths(string Helper, string Output);

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 3 || args[0] != "--observe-consented")
            return;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.Run(new Panel(new(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]))));
    }
}
