using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace VisionPro
{
    /// <summary>Local Modbus test station. The journal permanently binds one station, recipe and source snapshot.</summary>
    internal sealed partial class ModbusLoopbackDialog : Form
    {
        private static readonly string[]                       RegisterNames = ["Ready", "Busy", "Done", "OK", "NG", "Error", "Ack", "Sequence", "Trigger", "ResultAck"];
        private static readonly UTF8Encoding                   StrictUtf8    = new(false, true);
        private readonly        string                         _actor;
        private readonly        Action<string, string, string> _audit;
        private readonly        Func<bool>                     _authorized;
        private readonly        string                         _journalPath;
        private readonly        PublishedRecipe                _recipe;
        private readonly        Runtime                        _runtime;
        private readonly        TimeSpan                       _timeout;
        private                 FileStream?                    _bindingLock, _sourceLease;
        private                 string?                        _boundSource;
        private                 ModbusLoopbackClient?          _client;
        private                 bool                           _clientBusy, _stopping, _closing, _closeAllowed, _revoked;
        private                 CancellationTokenSource?       _clientCancellation;
        private                 Task?                          _clientTask, _stopTask;
        private                 ushort[]?                      _registers;
        private                 ModbusLoopbackServer?          _server;

        /// <summary>建立 Modbus 檢測模擬器；驗證配方快照、固定日誌路徑與逾時，並恢復先前儲存的站點綁定路徑。</summary>
        internal ModbusLoopbackDialog(string journalPath, PublishedRecipe recipe, Runtime runtime, TimeSpan timeout, Func<bool> authorized, Action<string, string, string> audit, string actor)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(journalPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(actor);
            ArgumentNullException.ThrowIfNull(runtime);

            if(timeout <= TimeSpan.Zero || timeout > TimeSpan.FromHours(1))
            {
                throw new ArgumentOutOfRangeException(nameof(timeout));
            }
            RecipeRepository.VerifySnapshot(recipe, true);
            _recipe = RecipeRepository.CopyPublishedSnapshot(recipe);

            if(!string.Equals(recipe.Hash, _recipe.Hash, StringComparison.Ordinal))
            {
                throw new InvalidDataException("配方快照於建立模擬器時變更。");
            }
            _journalPath = Path.GetFullPath(journalPath);
            _runtime     = runtime;
            _timeout     = timeout;
            _authorized  = authorized ?? throw new ArgumentNullException(nameof(authorized));
            _audit       = audit      ?? throw new ArgumentNullException(nameof(audit));
            _actor       = actor;
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);
            _actorText.Text  =  actor;
            _recipeText.Text =  $"{_recipe.Recipe.Product} / {_recipe.Recipe.PartNumber} / v{_recipe.Recipe.Version}";
            _choose.Click    += (_, _) => ChooseFile();
            _start.Click     += (_, _) => StartServer();
            _stop.Click      += (_, _) => _ = StopAsync("user");
            _refresh.Click   += (_, _) => BeginClient("Read",      null);
            _trigger.Click   += (_, _) => BeginClient("Trigger",   true);
            _ack.Click       += (_, _) => BeginClient("ResultAck", false);
            _close.Click     += (_, _) => Close();

            _pollTimer.Tick += (_, _) =>
            {
                if(_server is null || _stopping || _closing)
                {
                    return;
                }

                if(!CheckAuthorization())
                {
                    RevokeAndStop();
                }
                else if(!_clientBusy)
                {
                    BeginClient("Read", null, quiet: true);
                }
            };

            // Recover the saved path for the operator; the binding is always re-read under its exclusive lock at Start.
            try
            {
                if(Directory.Exists(_journalPath))
                {
                    RequireLocalDirectory(_journalPath, false);
                    string bindingPath = Path.Combine(_journalPath, "StationBinding.txt");

                    if(File.Exists(bindingPath))
                    {
                        var binding = ReadBinding(bindingPath);
                        VerifyRecipe(binding);
                        _source.Text      = binding.Source;
                        _stationText.Text = binding.StationId.ToString("D");
                    }
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                Append("無法讀取既有站別設定：" + error.Message);
            }
            UpdateControls();
        }

        private static void RequireLocalDirectory(string path, bool create)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full)!;

            if(root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType != DriveType.Fixed)
            {
                throw new InvalidDataException("僅允許本機固定磁碟。");
            }
            var chain = new Stack<DirectoryInfo>();

            for(DirectoryInfo? directory = new(full); directory is not null; directory = directory.Parent)
                chain.Push(directory);

            foreach(var directory in chain)
            {
                if(create && !directory.Exists)
                {
                    directory.Create();
                }

                if((File.GetAttributes(directory.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                {
                    throw new InvalidDataException("禁止使用重新解析點或非目錄路徑。");
                }
            }
        }

        private static void RequireLocalFile(string path)
        {
            RequireLocalDirectory(Path.GetDirectoryName(path)!, false);

            if((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            {
                throw new InvalidDataException("禁止使用重新解析點、目錄或裝置檔案。");
            }
        }

        private static void ChooseLocalImage(string path)
        {
            RequireLocalFile(path);

            if(Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".bmp" or ".jpg" or ".jpeg" or ".pgm" or ".ppm"))
            {
                throw new InvalidDataException("僅允許 PNG、BMP、JPEG、PGM、PPM 離線影像。");
            }
        }

        private void ChooseFile()
        {
            if(!CheckAuthorization())
            {
                RevokeAndStop();
                return;
            }
            using var dialog = new OpenFileDialog { Filter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm", CheckFileExists = true, Multiselect = false, DereferenceLinks = false };

            if(dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                string full = Path.GetFullPath(dialog.FileName);
                ChooseLocalImage(full);
                _source.Text = full;
                UpdateControls();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                Append(error.Message);
            }
        }

        private static StationBinding ReadBinding(string path)
        {
            RequireLocalFile(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(stream.Length is <= 0 or > 32768)
            {
                throw new InvalidDataException("站別設定大小無效。");
            }
            byte[] bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            string[] fields = StrictUtf8.GetString(bytes).Split('\n');

            if(fields.Length != 7 || fields[0] != "VisionPro.ModbusStation/1" || !Guid.TryParseExact(fields[1], "N", out var station) || station == Guid.Empty || !Guid.TryParseExact(fields[2], "N", out var recipe) || recipe == Guid.Empty || !int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version <= 0 || !IsHash(fields[4]) || !IsHash(fields[6]))
            {
                throw new InvalidDataException("站別設定格式無效。");
            }
            string source = StrictUtf8.GetString(Convert.FromBase64String(fields[5]));

            if(!Path.IsPathFullyQualified(source) || !string.Equals(Path.GetFullPath(source), source, StringComparison.Ordinal))
            {
                throw new InvalidDataException("站別影像路徑無效。");
            }
            return new StationBinding(station, recipe, version, fields[4], source, fields[6]);
        }

        private static bool IsHash(string value) => value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

        private void VerifyRecipe(StationBinding binding)
        {
            if(binding.RecipeId != _recipe.Recipe.Id || binding.RecipeVersion != _recipe.Recipe.Version || !string.Equals(binding.RecipeHash, _recipe.Hash, StringComparison.Ordinal))
            {
                throw new InvalidDataException("此 Modbus 日誌已綁定其他配方或版本，禁止混用。");
            }
        }

        private Guid BindStation(string source)
        {
            RequireLocalDirectory(_journalPath, true);
            string lockPath = Path.Combine(_journalPath, "StationBinding.lock");

            if(File.Exists(lockPath))
            {
                RequireLocalFile(lockPath);
            }
            _bindingLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            RequireLocalFile(lockPath);
            ChooseLocalImage(source);

            // Keep the source open read-only throughout the entire service lifetime.
            // On Windows this prohibits writers/deletion and lets Runtime read exactly these bytes.
            _sourceLease = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(_sourceLease.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
            {
                throw new InvalidDataException("影像大小無效。");
            }
            string         sourceHash  = Convert.ToHexString(SHA256.HashData(_sourceLease));
            string         bindingPath = Path.Combine(_journalPath, "StationBinding.txt");
            StationBinding binding;

            if(File.Exists(bindingPath))
            {
                binding = ReadBinding(bindingPath);
                VerifyRecipe(binding);

                if(!string.Equals(binding.Source, source, StringComparison.OrdinalIgnoreCase) || binding.SourceHash != sourceHash)
                {
                    throw new InvalidDataException("此 Modbus 日誌已綁定其他影像路徑或內容，禁止混用。");
                }
            }
            else
            {
                if(Directory.EnumerateFiles(_journalPath, "*.xml").Any() || _bindingLock.Length != 0)
                {
                    throw new InvalidDataException("站別設定遺失，禁止為現有日誌重新分配站別。");
                }
                binding = new StationBinding(Guid.NewGuid(), _recipe.Recipe.Id, _recipe.Recipe.Version, _recipe.Hash, source, sourceHash);
                string contents  = string.Join("\n", "VisionPro.ModbusStation/1", binding.StationId.ToString("N"), binding.RecipeId.ToString("N"), binding.RecipeVersion.ToString(CultureInfo.InvariantCulture), binding.RecipeHash, Convert.ToBase64String(StrictUtf8.GetBytes(binding.Source)), binding.SourceHash);
                string temporary = bindingPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

                try
                {
                    using(FileStream output = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        output.Write(StrictUtf8.GetBytes(contents));
                        output.Flush(true);
                    }
                    File.Move(temporary, bindingPath);
                }
                finally
                {
                    if(File.Exists(temporary))
                    {
                        File.Delete(temporary);
                    }
                }
            }

            if(_bindingLock.Length == 0)
            {
                _bindingLock.WriteByte(1);
                _bindingLock.Flush(true);
            }
            _boundSource      = binding.Source;
            _stationText.Text = binding.StationId.ToString("D");
            return binding.StationId;
        }

        private bool CheckAuthorization()
        {
            if(_revoked || _closing || _stopping)
            {
                return false;
            }

            try
            {
                return _authorized();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                return false;
            }
        }

        private void RevokeAndStop()
        {
            if(_revoked)
            {
                return;
            }
            _revoked = true;
            Append("授權失效，停止本機模擬服務。");
            _ = StopAsync("authorization-expired");
            UpdateControls();
        }

        private void StartServer()
        {
            if(_server is not null || _closing || _stopping || _revoked)
            {
                return;
            }

            if(!CheckAuthorization())
            {
                RevokeAndStop();
                return;
            }
            _stopTask = null;
            string target = "127.0.0.1:" + _port.Value.ToString(CultureInfo.InvariantCulture);

            try
            {
                _audit("Modbus.Start", target, "requested");
                string source    = Path.GetFullPath(_source.Text);
                Guid   stationId = BindStation(source);
                _server = new ModbusLoopbackServer(_journalPath, stationId, InspectAuthorizedAsync, _timeout, (int)_port.Value, () => _runtime.State);
                _server.Start();
                _client             = new ModbusLoopbackClient(_server.Port, TimeSpan.FromSeconds(5));
                _clientCancellation = new CancellationTokenSource();
                target              = $"127.0.0.1:{_server.Port}";
                _endpoint.Text      = target;
                _audit("Modbus.Start", target, "success");
                Append($"已啟動 {target}，Unit ID {ModbusLoopbackServer.UnitId}。");
                _pollTimer.Start();
                BeginClient("Read", null);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                Append("啟動失敗：" + error.Message);
                TryAudit("Modbus.Start", target, "error");
                _ = StopAsync("start-failed");
            }
            UpdateControls();
        }

        private async Task<InspectionProtocolResult> InspectAuthorizedAsync(Guid id, ushort sequence, CancellationToken token)
        {
            Task<InspectionOutput>? running = null;

            await InvokeAsync(() =>
                {
                    token.ThrowIfCancellationRequested();

                    if(!CheckAuthorization())
                    {
                        TryAudit("Modbus.RuntimeInspect", id.ToString("D"), "denied");
                        RevokeAndStop();
                        throw new UnauthorizedAccessException("AuthorizationExpired");
                    }

                    try
                    {
                        _audit("Modbus.RuntimeInspect", id.ToString("D"), "requested");
                    }
                    catch(Exception error) when(error is not OutOfMemoryException)
                    {
                        RevokeAndStop();
                        throw new InvalidOperationException("AuditUnavailable", error);
                    }
                    token.ThrowIfCancellationRequested();
                    string source = _boundSource ?? throw new InvalidOperationException("未綁定影像來源。");
                    ChooseLocalImage(source);
                    running = _runtime.InspectAsync(_recipe, source, $"MODBUS-{sequence:D5}", "MODBUS-LOOPBACK", _timeout, token, persist: true, render: false, actor: _actor, requestId: id);
                }, CancellationToken.None)
                .ConfigureAwait(false);
            using InspectionOutput result = await (running ?? throw new InvalidOperationException("Runtime 未啟動。")).ConfigureAwait(false);
            return new InspectionProtocolResult(result.Record.RequestId, result.Record.Status, result.Record.Detail);
        }

        private void BeginClient(string action, bool? trigger, bool quiet = false)
        {
            if(_client is null || _clientCancellation is null || _clientBusy || _closing || _stopping)
            {
                return;
            }

            if(!CheckAuthorization())
            {
                RevokeAndStop();
                return;
            }
            _clientBusy = true;
            UpdateControls();
            _clientTask = ExchangeAsync(_client, _clientCancellation.Token, action, trigger, quiet);
        }

        private async Task ExchangeAsync(ModbusLoopbackClient client, CancellationToken token, string action, bool? trigger, bool quiet)
        {
            string target = _endpoint.Text;

            try
            {
                // Always read current server registers before writing. A lost reply never causes an automatic new trigger.
                ushort[] current = await client.ReadAsync(0, ModbusLoopbackServer.RegisterCount, token);
                DisplayRegisters(current);

                if(trigger.HasValue)
                {
                    token.ThrowIfCancellationRequested();

                    if(!CheckAuthorization())
                    {
                        RevokeAndStop();
                        return;
                    }
                    ushort sequence = current[ModbusLoopbackServer.Sequence];

                    if(trigger.Value)
                    {
                        if(current[ModbusLoopbackServer.Ready] != 1 || sequence == ushort.MaxValue)
                        {
                            throw new InvalidOperationException("服務未 Ready 或序號已達上限。");
                        }
                        sequence = checked((ushort)(sequence + 1));
                    }
                    else if(current[ModbusLoopbackServer.Done] != 1 || sequence == 0)
                    {
                        throw new InvalidOperationException("尚無可確認的結果。");
                    }
                    target = sequence.ToString(CultureInfo.InvariantCulture);
                    _audit("Modbus." + action, target, "requested");

                    if(trigger.Value)
                    {
                        await client.TriggerAsync(sequence, token);
                    }
                    else
                    {
                        await client.AcknowledgeAsync(sequence, token);
                    }
                    TryAudit("Modbus." + action, target, "success");
                    Append($"{action} #{sequence} 已收到 TCP 回覆。");
                    DisplayRegisters(await client.ReadAsync(0, ModbusLoopbackServer.RegisterCount, token));
                }
                else if(!quiet)
                {
                    Append("已讀取實際 Holding Registers。");
                }
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested)
            {
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                _registers         = null;
                _registerText.Text = "狀態未知，請重新讀取。";
                _sequenceText.Text = "未知";
                Append("TCP 操作失敗：" + error.Message + "；請先重新讀取序號與狀態。");

                if(trigger.HasValue)
                {
                    TryAudit("Modbus." + action, target, "error");
                }
            }
            finally
            {
                _clientBusy = false;
                UpdateControls();
            }
        }

        private void DisplayRegisters(ushort[] registers)
        {
            if(registers.Length != RegisterNames.Length)
            {
                throw new InvalidDataException("暫存器數量不符。");
            }
            _registers         = registers;
            _sequenceText.Text = registers[ModbusLoopbackServer.Sequence].ToString(CultureInfo.InvariantCulture);
            _registerText.Text = string.Join(Environment.NewLine, registers.Select((value, address) => $"{address:D2}  {RegisterNames[address],-10}  {value}"));
        }

        private Task StopAsync(string reason)
        {
            if(_stopTask is not null)
            {
                return _stopTask;
            }

            if(_server is null && _bindingLock is null && _sourceLease is null)
            {
                return Task.CompletedTask;
            }
            _stopping = true;
            _pollTimer.Stop();
            _endpoint.Text = "停止中";
            UpdateControls();
            return _stopTask = StopCoreAsync(reason);
        }

        private async Task StopCoreAsync(string reason)
        {
            await Task.Yield();
            bool success = true;
            TryAudit("Modbus.Stop", reason, "requested");
            _clientCancellation?.Cancel();

            try
            {
                if(_server is not null)
                {
                    await _server.DisposeAsync();
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                success = false;
                Append("停止服務失敗：" + error.Message);
            }
            finally
            {
                try
                {
                    if(_clientTask is not null)
                    {
                        await _clientTask;
                    }
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    success = false;
                    Append("Client 結束失敗：" + error.Message);
                }
                _clientCancellation?.Dispose();
                _sourceLease?.Dispose();
                _bindingLock?.Dispose();
                _clientCancellation = null;
                _sourceLease        = _bindingLock = null;
                _server             = null;
                _client             = null;
                _boundSource        = null;
                _clientTask         = null;
                _registers          = null;
                _clientBusy         = _stopping = false;
                _endpoint.Text      = success ? "已停止" : "停止失敗";
                _registerText.Text  = "服務未啟動。";

                if(!success)
                {
                    _revoked = true;
                }
                TryAudit("Modbus.Stop", reason, success ? "success" : "error");
                UpdateControls();
            }
        }

        private void TryAudit(string action, string target, string outcome)
        {
            try
            {
                _audit(action, target, outcome);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                Append($"稽核失敗：{action} / {outcome}");
            }
        }

        private void UpdateControls()
        {
            bool editable                    = !_closing && !_stopping && !_revoked;
            bool idle                        = editable  && _server is null;
            bool connected                   = editable  && _client is not null && !_clientBusy;
            _choose.Enabled  = _port.Enabled = idle;
            _start.Enabled   = idle      && _source.TextLength > 0;
            _stop.Enabled    = !_closing && !_stopping && _server is not null;
            _refresh.Enabled = connected;
            _trigger.Enabled = connected && _registers is { } r && r[ModbusLoopbackServer.Ready] == 1 && r[ModbusLoopbackServer.Sequence] < ushort.MaxValue;
            _ack.Enabled     = connected && _registers is { } a && a[ModbusLoopbackServer.Done]  == 1 && a[ModbusLoopbackServer.Sequence] > 0;
            _close.Enabled   = !_closing;
        }

        private void Append(string message)
        {
            if(_log.TextLength > 64000)
            {
                _log.Text = _log.Text[^32000..];
            }
            _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            _log.SelectionStart = _log.TextLength;
            _log.ScrollToCaret();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);

            if(_closeAllowed || e.Cancel)
            {
                return;
            }
            e.Cancel = true;

            if(_closing)
            {
                return;
            }
            _closing = true;
            _pollTimer.Stop();
            UpdateControls();
            _ = CloseAfterStopAsync();
        }

        private async Task CloseAfterStopAsync()
        {
            await Task.Yield();
            await StopAsync("dialog-close");
            _closeAllowed = true;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                _pollTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed record StationBinding(Guid StationId, Guid RecipeId, int RecipeVersion, string RecipeHash, string Source, string SourceHash);
    }
}
