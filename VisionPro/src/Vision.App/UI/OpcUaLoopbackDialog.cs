using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace VisionPro
{
    internal sealed partial class OpcUaLoopbackDialog : Form
    {
        private readonly string                         _actor;
        private readonly Action<string, string, string> _audit;
        private readonly Func<bool>                     _authorized;
        private readonly string                         _journalPath;
        private readonly PublishedRecipe                _recipe;
        private readonly Runtime                        _runtime;
        private readonly TimeSpan                       _timeout;
        private          FileStream?                    _bindingLock, _sourceLease;
        private          string?                        _boundSource;
        private          bool                           _busy, _closing, _closeAllowed;
        private          OpcUaLoopbackClient?           _client;
        private volatile bool                           _revoked;
        private          OpcUaLoopbackServer?           _server;
        private          CancellationTokenSource?       _session;
        private          OpcUaLoopbackServer.Handshake? _state;
        private volatile bool                           _stopping;

        internal OpcUaLoopbackDialog(string journalPath, PublishedRecipe recipe, Runtime runtime, TimeSpan timeout, Func<bool> authorized, Action<string, string, string> audit, string actor)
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

            if(_recipe.Hash != recipe.Hash)
            {
                throw new InvalidDataException("配方快照不符。");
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
            _recipeText.Text =  $"{recipe.Recipe.Product} / {recipe.Recipe.PartNumber} / v{recipe.Recipe.Version}";
            _choose.Click    += (_,       _) => ChooseFile();
            _start.Click     += async (_, _) => await OperateAsync(StartAsync);
            _stop.Click      += async (_, _) => await OperateAsync(StopAsync);
            _refresh.Click   += async (_, _) => await OperateAsync(() => ExchangeAsync(null));
            _trigger.Click   += async (_, _) => await OperateAsync(() => ExchangeAsync(true));
            _ack.Click       += async (_, _) => await OperateAsync(() => ExchangeAsync(false));
            _close.Click     += (_,       _) => Close();

            _pollTimer.Tick += async (_, _) =>
            {
                if(!Allowed())
                {
                    _revoked = true;
                    _session?.Cancel();
                }

                if(_busy)
                {
                    return;
                }

                if(_revoked || _closing)
                {
                    await OperateAsync(StopAsync);
                }
                else if(_client is not null)
                {
                    await OperateAsync(() => ExchangeAsync(null));
                }
            };
            UpdateControls();
        }

        private bool Allowed()
        {
            if(_revoked || _stopping || _closing)
            {
                return false;
            }

            try
            {
                return _authorized();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private static void RequireLocalFile(string path)
        {
            _ = OpcUaLoopbackServer.LocalDirectory(Path.GetDirectoryName(path)!, false);

            if((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            {
                throw new InvalidDataException("僅允許一般本機檔案。");
            }
        }

        private void ChooseFile()
        {
            if(!Allowed())
            {
                return;
            }
            using var dialog = new OpenFileDialog { Filter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm", CheckFileExists = true, Multiselect = false, DereferenceLinks = false };

            if(dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                string path = Path.GetFullPath(dialog.FileName);
                RequireLocalFile(path);
                _source.Text = path;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                Append(ex.Message);
            }
            UpdateControls();
        }

        private Guid BindStation()
        {
            string path   = OpcUaLoopbackServer.LocalDirectory(_journalPath, true);
            string source = Path.GetFullPath(_source.Text);
            RequireLocalFile(source);

            if(Path.GetExtension(source).ToLowerInvariant() is not (".png" or ".bmp" or ".jpg" or ".jpeg" or ".pgm" or ".ppm"))
            {
                throw new InvalidDataException("影像格式無效。");
            }
            string lockPath = Path.Combine(path, "StationBinding.lock");

            if(File.Exists(lockPath))
            {
                RequireLocalFile(lockPath);
            }
            _bindingLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            RequireLocalFile(lockPath);
            _sourceLease = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(_sourceLease.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
            {
                throw new InvalidDataException("影像大小無效。");
            }
            string hash     = Convert.ToHexString(SHA256.HashData(_sourceLease));
            string identity = string.Join("\n", _recipe.Recipe.Id.ToString("N"), _recipe.Recipe.Version.ToString(CultureInfo.InvariantCulture), _recipe.Hash, Convert.ToBase64String(Encoding.UTF8.GetBytes(source)), hash);
            string binding  = Path.Combine(path, "StationBinding.txt");
            Guid   station;

            if(File.Exists(binding))
            {
                RequireLocalFile(binding);
                using var input = new FileStream(binding, FileMode.Open, FileAccess.Read, FileShare.Read);

                if(input.Length is <= 0 or > 32768)
                {
                    throw new InvalidDataException("站別設定大小無效。");
                }
                byte[] bytes = new byte[(int)input.Length];
                input.ReadExactly(bytes);
                string   content = new UTF8Encoding(false, true).GetString(bytes);
                string[] fields  = content.Split('\n', 3);

                if(fields.Length != 3 || fields[0] != "VisionPro.OpcUaStation/1" || !Guid.TryParseExact(fields[1], "N", out station) || station == Guid.Empty || fields[2] != identity)
                {
                    throw new InvalidDataException("站別已綁定其他配方或影像，或設定損毀。");
                }
            }
            else
            {
                if(_bindingLock.Length != 0 || Directory.EnumerateFiles(path, "*.xml").Any())
                {
                    throw new InvalidDataException("站別設定遺失，禁止重新分配。");
                }
                station = Guid.NewGuid();
                string temp = binding + "." + Guid.NewGuid().ToString("N") + ".tmp";

                try
                {
                    using(var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        output.Write(Encoding.UTF8.GetBytes($"VisionPro.OpcUaStation/1\n{station:N}\n{identity}"));
                        output.Flush(true);
                    }
                    File.Move(temp, binding);
                }
                finally
                {
                    if(File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
            }

            if(_bindingLock.Length == 0)
            {
                _bindingLock.WriteByte(1);
                _bindingLock.Flush(true);
            }
            _boundSource      = source;
            _stationText.Text = station.ToString("D");
            return station;
        }

        private async Task StartAsync()
        {
            if(_server is not null || !Allowed())
            {
                return;
            }
            _session = new CancellationTokenSource();
            string target = "127.0.0.1:" + _port.Value.ToString(CultureInfo.InvariantCulture);

            try
            {
                _audit("OpcUa.Start", target, "requested");
                Guid station = BindStation();
                _server = new OpcUaLoopbackServer(_journalPath, station, InspectAsync, _timeout, Allowed, () => _runtime.State, (int)_port.Value);
                _pollTimer.Start();
                await _server.StartAsync(_session.Token);
                _client        = await OpcUaLoopbackClient.ConnectAsync(_server, _session.Token);
                _endpoint.Text = _server.Endpoint;
                _audit("OpcUa.Start", _server.Endpoint, "success");
                Append("本機 OPC UA 已連線；SecurityPolicy None 僅供離線模擬，不寫入量產紀錄。");
                await ExchangeAsync(null);
            }
            catch
            {
                TryAudit("OpcUa.Start", target, "error");
                await StopAsync();
                throw;
            }
        }

        private async Task<InspectionProtocolResult> InspectAsync(Guid id, ushort sequence, CancellationToken token)
        {
            Task<InspectionOutput>? running = null;

            await InvokeAsync(() =>
                {
                    token.ThrowIfCancellationRequested();

                    if(!Allowed())
                    {
                        throw new UnauthorizedAccessException("AuthorizationExpired");
                    }
                    _audit("OpcUa.RuntimeInspect", id.ToString("D"), "requested");
                    string source = _boundSource ?? throw new InvalidOperationException("未綁定影像。");
                    RequireLocalFile(source);
                    running = _runtime.InspectAsync(_recipe, source, $"OPCUA-{sequence:D5}", "OPCUA-LOOPBACK", _timeout, token, persist: false, render: false, actor: _actor, requestId: id);
                }, CancellationToken.None)
                .ConfigureAwait(false);
            using var result = await (running ?? throw new InvalidOperationException("Runtime 未啟動。")).ConfigureAwait(false);
            return new InspectionProtocolResult(result.Record.RequestId, result.Record.Status, result.Record.Detail);
        }

        private async Task ExchangeAsync(bool? trigger)
        {
            if(_client is null || _session is null || !Allowed())
            {
                return;
            }
            OpcUaLoopbackClient           client  = _client;
            CancellationToken             token   = _session.Token;
            OpcUaLoopbackServer.Handshake current = await client.ReadAsync(token);
            Display(current);

            if(trigger is null)
            {
                return;
            }
            token.ThrowIfCancellationRequested();

            if(!Allowed())
            {
                throw new UnauthorizedAccessException();
            }
            ushort sequence = current.Sequence;

            if(trigger.Value)
            {
                if(!current.Ready || sequence == ushort.MaxValue)
                {
                    throw new InvalidOperationException("尚未 Ready。");
                }
                sequence = checked((ushort)(sequence + 1));
            }
            else if(!current.Done || sequence == 0)
            {
                throw new InvalidOperationException("尚無待確認結果。");
            }
            string action = trigger.Value ? "OpcUa.Trigger" : "OpcUa.ResultAck";
            string target = sequence.ToString(CultureInfo.InvariantCulture);
            _audit(action, target, "requested");

            try
            {
                if(trigger.Value)
                {
                    await client.TriggerAsync(sequence, token);
                }
                else
                {
                    await client.AckAsync(sequence, token);
                }
                TryAudit(action, target, "success");
                Append($"{action} #{sequence} 已收到 UA 回覆。");
                Display(await client.ReadAsync(token));
            }
            catch
            {
                TryAudit(action, target, "error");
                throw;
            }
        }

        private void Display(OpcUaLoopbackServer.Handshake state)
        {
            _state             = state;
            _sequenceText.Text = state.Sequence.ToString(CultureInfo.InvariantCulture);
            _registerText.Text = string.Join(Environment.NewLine, OpcUaLoopbackServer.StateNames.Select((name, i) => $"{name,-12} {state.Flags[i]}")) + Environment.NewLine + $"StateRevision {state.Revision}";
        }

        private async Task StopAsync()
        {
            _stopping = true;
            _pollTimer.Stop();
            _session?.Cancel();
            bool success = true;
            TryAudit("OpcUa.Stop", _endpoint.Text, "requested");

            try
            {
                // Stop admission and await in-flight inspection before releasing source or journal.
                if(_server is not null)
                {
                    await _server.DisposeAsync();
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                success = false;
                Append(ex.Message);
            }

            try
            {
                if(_client is not null)
                {
                    await _client.DisposeAsync();
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                success = false;
                Append(ex.Message);
            }
            finally
            {
                _session?.Dispose();
                _sourceLease?.Dispose();
                _bindingLock?.Dispose();
                _session     = null;
                _sourceLease = _bindingLock = null;
                _client      = null;
                _server      = null;
                _boundSource = null;
                _state       = null;
                _stopping    = false;

                if(!success)
                {
                    _revoked = true;
                }
                _endpoint.Text     = success ? "已停止" : "停止失敗";
                _registerText.Text = "服務未啟動。";
                _sequenceText.Text = "未知";
                TryAudit("OpcUa.Stop", _endpoint.Text, success ? "success" : "error");
            }
        }

        private async Task OperateAsync(Func<Task> operation)
        {
            if(_busy)
            {
                return;
            }
            _busy = true;
            UpdateControls();

            try
            {
                await operation();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                _state             = null;
                _registerText.Text = "狀態未知，請重新讀取。";
                _sequenceText.Text = "未知";
                Append("操作失敗：" + ex.Message);
            }
            finally
            {
                if((_closing || _revoked) && (_server is not null || _session is not null))
                {
                    await StopAsync();
                }
                _busy = false;
                UpdateControls();

                if(_closing)
                {
                    _closeAllowed = true;
                    Close();
                }
            }
        }

        private void TryAudit(string action, string target, string outcome)
        {
            try
            {
                _audit(action, target, outcome);
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                Append("稽核失敗：" + action);
            }
        }

        private void UpdateControls()
        {
            bool idle                        = !_busy && !_closing && !_revoked && _server is null;
            bool connected                   = !_busy && !_closing && !_revoked && _client is not null;
            _choose.Enabled  = _port.Enabled = idle;
            _start.Enabled   = idle   && _source.TextLength > 0;
            _stop.Enabled    = !_busy && !_closing && _server is not null;
            _refresh.Enabled = connected;
            _trigger.Enabled = connected && _state?.Ready == true;
            _ack.Enabled     = connected && _state?.Done  == true;
            _close.Enabled   = !_closing;
        }

        private void Append(string message)
        {
            if(_log.TextLength > 64000)
            {
                _log.Text = _log.Text[^32000..];
            }
            _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);

            if(_closeAllowed || e.Cancel)
            {
                return;
            }
            e.Cancel = true;
            _closing = true;
            _session?.Cancel();
            _pollTimer.Stop();
            UpdateControls();

            if(!_busy)
            {
                _ = OperateAsync(async () =>
                {
                    await Task.Yield();
                    await StopAsync();
                });
            }
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                _pollTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
