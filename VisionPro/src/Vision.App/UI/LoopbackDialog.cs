using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

namespace VisionPro;

/// <summary>Local-only simulator. Closing waits for the accepted inspection and all socket work to finish.</summary>
internal sealed class LoopbackDialog : Form
{
    private readonly string _journalPath;
    private readonly PublishedRecipe _recipe;
    private readonly Runtime _runtime;
    private readonly TimeSpan _timeout;
    private readonly Func<bool> _authorized;
    private readonly Action<string, string, string> _audit;
    private readonly string _actor;
    private readonly TextBox _folder = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly NumericUpDown _port = new() { Minimum = 0, Maximum = 65535, Value = 0, Width = 110 };
    private readonly Label _endpoint = new() { AutoSize = true, Text = "尚未啟動" };
    private readonly TextBox _filename = new() { Dock = DockStyle.Fill, MaxLength = 255 };
    private readonly TextBox _serial = new() { Dock = DockStyle.Fill, MaxLength = 128 };
    private readonly TextBox _lot = new() { Dock = DockStyle.Fill, MaxLength = 128 };
    private readonly TextBox _requestId = new() { Dock = DockStyle.Fill, MaxLength = 36 };
    private readonly Label _lastId = new() { AutoSize = true, Text = "尚無可重試的 Inspect 請求" };
    private readonly TextBox _output = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both,
        WordWrap = false
    };
    private readonly Button _browse = MakeButton("選擇資料夾");
    private readonly Button _chooseFile = MakeButton("選擇影像");
    private readonly Button _start = MakeButton("啟動服務");
    private readonly Button _stop = MakeButton("停止服務");
    private readonly Button _newId = MakeButton("產生新 ID");
    private readonly Button _status = MakeButton("Status");
    private readonly Button _inspect = MakeButton("Inspect");
    private readonly Button _retry = MakeButton("原樣重試");
    private readonly Button _ack = MakeButton("ResultAck");
    private readonly Button _close = MakeButton("關閉");
    private readonly System.Windows.Forms.Timer _authorizationTimer = new() { Interval = 500 };

    private LoopbackInspectionServer? _server;
    private LoopbackInspectionClient? _client;
    private CancellationTokenSource? _clientCancellation;
    private Task? _clientTask;
    private Task? _stopTask;
    private InspectionProtocolRequest? _lastInspection;
    private bool _stopping;
    private bool _closing;
    private bool _closeAllowed;
    private bool _revoked;

    // audit(action, target, outcome): the caller supplies a closure bound to the current session.
    internal LoopbackDialog(string journalPath, PublishedRecipe recipe, Runtime runtime, TimeSpan timeout,
        Func<bool> authorized, Action<string, string, string> audit, string actor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(journalPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentNullException.ThrowIfNull(runtime);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        RecipeRepository.VerifySnapshot(recipe, true);
        _recipe = RecipeRepository.CreatePreview(recipe.Recipe, recipe.GoldenSample) with { IsPublished = true };
        if (!string.Equals(recipe.Hash, _recipe.Hash, StringComparison.Ordinal))
            throw new InvalidDataException("配方快照於建立模擬器時變更。");
        _journalPath = journalPath;
        _runtime = runtime;
        _timeout = timeout;
        _authorized = authorized ?? throw new ArgumentNullException(nameof(authorized));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _actor = actor;

        Text = "離線 TCP 檢測模擬器";
        Font = new Font("Microsoft JhengHei UI", 10);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(850, 710);
        MinimumSize = new Size(740, 620);
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Font;

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 0,
            AutoScroll = true
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow(table, "操作者", new Label { AutoSize = true, Text = _actor });
        AddRow(table, "已發布配方", new Label
        {
            AutoSize = true, Text = $"{_recipe.Recipe.Product} / {_recipe.Recipe.PartNumber} / v{_recipe.Recipe.Version}",
            MaximumSize = new Size(620, 0)
        });
        AddRow(table, "來源資料夾", WithButton(_folder, _browse));
        AddRow(table, "監聽埠", Flow(_port, new Label { AutoSize = true, Text = "0 = 自動配置（僅 127.0.0.1）", Margin = new Padding(8, 8, 0, 0) }));
        AddRow(table, "服務", Flow(_start, _stop, _endpoint));
        AddRow(table, "影像檔名", WithButton(_filename, _chooseFile));
        AddRow(table, "Serial", _serial);
        AddRow(table, "Lot", _lot);
        AddRow(table, "Request ID", WithButton(_requestId, _newId));
        AddRow(table, "上次 Inspect", _lastId);
        AddRow(table, "模擬器", Flow(_status, _inspect, _retry, _ack));
        AddRow(table, "實際 TCP 回覆", _output, grow: true);
        AddRow(table, "", Flow(_close));
        Controls.Add(table);

        _requestId.Text = Guid.NewGuid().ToString("D");
        _browse.Click += (_, _) => Browse();
        _chooseFile.Click += (_, _) => ChooseFile();
        _newId.Click += (_, _) => _requestId.Text = Guid.NewGuid().ToString("D");
        _start.Click += (_, _) => StartServer();
        _stop.Click += (_, _) => _ = StopAsync("user");
        _status.Click += (_, _) => BeginClient("Status", () => InspectionProtocolRequest.Status());
        _inspect.Click += (_, _) => BeginClient("Inspect", BuildInspection);
        _retry.Click += (_, _) => BeginClient("Retry", () => _lastInspection ??
            throw new InvalidOperationException("尚無可重試的 Inspect 請求。"));
        _ack.Click += (_, _) => BeginClient("ResultAck", () => InspectionProtocolRequest.Ack(ReadId()));
        _close.Click += (_, _) => Close();
        _authorizationTimer.Tick += (_, _) =>
        {
            if (_server is not null && !_stopping && !CheckAuthorization())
                RevokeAndStop();
        };
        UpdateControls();
    }

    private static Button MakeButton(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(76, 29) };

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = false };
        flow.Controls.AddRange(controls);
        return flow;
    }

    private static TableLayoutPanel WithButton(Control field, Button button)
    {
        var table = new TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.Controls.Add(field, 0, 0);
        table.Controls.Add(button, 1, 0);
        return table;
    }

    private static void AddRow(TableLayoutPanel table, string title, Control field, bool grow = false)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(grow ? SizeType.Percent : SizeType.AutoSize, grow ? 100 : 0));
        table.Controls.Add(new Label { Text = title, AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, 0, row);
        if (grow) field.MinimumSize = new Size(0, 120);
        table.Controls.Add(field, 1, row);
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog { Description = "選擇本機檢測影像資料夾", UseDescriptionForTitle = true };
        if (_folder.TextLength > 0) dialog.SelectedPath = _folder.Text;
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _folder.Text = dialog.SelectedPath;
            _filename.Clear();
        }
    }

    private void ChooseFile()
    {
        if (_folder.TextLength == 0)
        {
            Append("請先選擇來源資料夾。");
            return;
        }
        using var dialog = new OpenFileDialog
        {
            InitialDirectory = _folder.Text, Filter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff",
            CheckFileExists = true, Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(_folder.Text)),
                Path.GetDirectoryName(Path.GetFullPath(dialog.FileName)), StringComparison.OrdinalIgnoreCase))
        {
            Append("影像必須直接位於已選擇的來源資料夾內。");
            return;
        }
        _filename.Text = Path.GetFileName(dialog.FileName);
    }

    private bool CheckAuthorization()
    {
        if (_revoked || _closing || _stopping) return false;
        try { return _authorized(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Append("授權檢查失敗，服務將停止。");
            return false;
        }
    }

    private void RevokeAndStop()
    {
        if (_revoked) return;
        _revoked = true;
        Append("授權已失效或權限不足；請關閉視窗並重新登入。");
        _ = StopAsync("authorization-expired");
        UpdateControls();
    }

    private void StartServer()
    {
        if (_server is not null || _stopping || _closing || _revoked) return;
        if (!CheckAuthorization())
        {
            RevokeAndStop();
            return;
        }
        if (_folder.TextLength == 0)
        {
            Append("請先選擇來源資料夾。");
            return;
        }
        _stopTask = null;
        string target = $"127.0.0.1:{(int)_port.Value}";
        try
        {
            _audit("Loopback.Start", target, "requested");
            _server = new LoopbackInspectionServer(_folder.Text, _journalPath, _recipe.Recipe.Id,
                _recipe.Recipe.Version, InspectAuthorizedAsync, _timeout, (int)_port.Value, () => _runtime.State);
            _server.Start();
            target = $"127.0.0.1:{_server.Port}";
            _client = new LoopbackInspectionClient(_server.Port, _timeout + TimeSpan.FromSeconds(15));
            _endpoint.Text = $"監聽中 {target}";
            _audit("Loopback.Start", target, "success");
            _authorizationTimer.Start();
            Append($"已啟動 {target}（僅本機）。");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Append("啟動失敗：" + error.Message);
            TryAudit("Loopback.Start", target, "error");
            _ = StopAsync("start-failed");
        }
        UpdateControls();
    }

    // Marshal authorization and the start of Runtime execution together to the UI thread.
    // The socket handler then awaits the real runtime result without blocking the message pump.
    private async Task<InspectionProtocolResult> InspectAuthorizedAsync(InspectionProtocolRequest request,
        string source, CancellationToken token)
    {
        Task<InspectionOutput>? running = null;
        // Never cancel the marshal itself: cancellation may race with starting Runtime.
        // Check the token on the UI thread, then always await any task that was started.
        await InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            string target = request.RequestId.ToString("D");
            if (!CheckAuthorization())
            {
                TryAudit("Loopback.RuntimeInspect", target, "denied");
                RevokeAndStop();
                throw new UnauthorizedAccessException("AuthorizationExpired");
            }
            try { _audit("Loopback.RuntimeInspect", target, "requested"); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                RevokeAndStop();
                throw new InvalidOperationException("AuditUnavailable", error);
            }
            token.ThrowIfCancellationRequested();
            running = _runtime.InspectAsync(_recipe, source, request.Serial, request.Lot, _timeout, token,
                persist: true, render: false);
        }, CancellationToken.None).ConfigureAwait(false);

        using var result = await (running ?? throw new InvalidOperationException("Runtime 未啟動。")).ConfigureAwait(false);
        return new(result.Record.RequestId, result.Record.Status, result.Record.Detail);
    }

    private Guid ReadId()
    {
        if (!Guid.TryParse(_requestId.Text, out Guid id) || id == Guid.Empty)
            throw new ArgumentException("Request ID 必須是有效且非空的 GUID。");
        return id;
    }

    private InspectionProtocolRequest BuildInspection()
    {
        if (string.IsNullOrWhiteSpace(_serial.Text) || string.IsNullOrWhiteSpace(_filename.Text))
            throw new ArgumentException("Inspect 必須填寫 Serial 與來源影像檔名。");
        return InspectionProtocolRequest.Inspect(ReadId(), _serial.Text, _lot.Text,
            _recipe.Recipe.Id, _recipe.Recipe.Version, _filename.Text);
    }

    private void BeginClient(string action, Func<InspectionProtocolRequest> build)
    {
        if (_client is null || _stopping || _closing || _clientCancellation is not null) return;
        if (!CheckAuthorization())
        {
            RevokeAndStop();
            return;
        }
        try
        {
            var request = build();
            string target = request.RequestId == Guid.Empty ? _endpoint.Text : request.RequestId.ToString("D");
            _audit("Loopback." + action, target, "requested");
            if (action == "Inspect")
            {
                _lastInspection = request;
                _lastId.Text = request.RequestId.ToString("D");
            }
            else if (action == "Retry")
            {
                // Restore the immutable previous payload; later field edits never alter retry content.
                _requestId.Text = request.RequestId.ToString("D");
                _serial.Text = request.Serial;
                _lot.Text = request.Lot;
                _filename.Text = request.Filename;
            }
            var cancellation = new CancellationTokenSource();
            _clientCancellation = cancellation;
            UpdateControls();
            _clientTask = ExchangeAsync(_client, request, action, target, cancellation);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Append("無法送出：" + error.Message);
            UpdateControls();
        }
    }

    private async Task ExchangeAsync(LoopbackInspectionClient client, InspectionProtocolRequest request,
        string action, string target, CancellationTokenSource cancellation)
    {
        try
        {
            Append($"送出 {action} / {target}");
            var response = await client.ExchangeAsync(request, cancellation.Token);
            Append(JsonSerializer.Serialize(response, VisionJson.Options));
            if (response.Result is { } result)
            {
                Append($"Result Record ID: {result.RecordId:D} / {result.Status}");
                Append($"檢測明細：{result.Detail}");
            }
            if (response.Error is { } error)
                Append($"服務錯誤：{error}");
            TryAudit("Loopback." + action, target, response.State);
        }
        catch (OperationCanceledException)
        {
            Append("本機 Client 已取消；若已受理，服務停止前仍會等待 Runtime 結束。");
            TryAudit("Loopback." + action, target, "cancelled");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Append($"TCP 請求失敗：{error.Message}");
            TryAudit("Loopback." + action, target, error is TimeoutException ? "timeout" : "error");
        }
        finally
        {
            _clientCancellation = null;
            cancellation.Dispose();
            UpdateControls();
        }
    }

    private Task StopAsync(string reason)
    {
        if (_stopTask is not null) return _stopTask;
        if (_server is null) return Task.CompletedTask;
        _stopping = true;
        _authorizationTimer.Stop();
        _endpoint.Text = "停止中，等待已受理的檢測結束";
        UpdateControls();
        return _stopTask = StopCoreAsync(_server, reason);
    }

    private async Task StopCoreAsync(LoopbackInspectionServer server, string reason)
    {
        TryAudit("Loopback.Stop", reason, "requested");
        _clientCancellation?.Cancel();
        var clientTask = _clientTask;
        bool success = true;
        try
        {
            await server.DisposeAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            success = false;
            Append("停止服務失敗：" + error.Message);
        }
        finally
        {
            try
            {
                if (clientTask is not null) await clientTask;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                success = false;
                Append("Client 結束失敗：" + error.Message);
            }
            _server = null;
            _client = null;
            _clientTask = null;
            _stopping = false;
            _endpoint.Text = success ? "已停止" : "停止失敗，請關閉視窗";
            if (!success) _revoked = true;
            TryAudit("Loopback.Stop", reason, success ? "success" : "error");
            UpdateControls();
        }
    }

    private void TryAudit(string action, string target, string outcome)
    {
        try { _audit(action, target, outcome); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Append($"稽核寫入失敗：{action} / {outcome}");
        }
    }

    private void UpdateControls()
    {
        bool editable = !_closing && !_stopping && !_revoked;
        bool idle = editable && _server is null;
        bool ready = editable && _client is not null && _clientCancellation is null;
        _browse.Enabled = _port.Enabled = _start.Enabled = idle;
        _stop.Enabled = !_closing && !_stopping && _server is not null;
        _filename.Enabled = _serial.Enabled = _lot.Enabled = _requestId.Enabled = _newId.Enabled =
            editable && _clientCancellation is null;
        _chooseFile.Enabled = _filename.Enabled;
        _status.Enabled = _inspect.Enabled = _ack.Enabled = ready;
        _retry.Enabled = ready && _lastInspection is not null;
        _close.Enabled = !_closing;
    }

    private void Append(string message)
    {
        // Bound the display log independently of the durable journal.
        if (_output.TextLength > 64000)
            _output.Text = _output.Text[^32000..];
        _output.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        _output.SelectionStart = _output.TextLength;
        _output.ScrollToCaret();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_closeAllowed || e.Cancel) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _authorizationTimer.Stop();
        UpdateControls();
        _ = CloseAfterStopAsync();
    }

    private async Task CloseAfterStopAsync()
    {
        // Always defer the second Close until the first FormClosing event has returned.
        await Task.Yield();
        await StopAsync("dialog-close");
        _closeAllowed = true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _authorizationTimer.Dispose();
        base.Dispose(disposing);
    }
}
