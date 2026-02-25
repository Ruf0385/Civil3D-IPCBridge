using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Civil3DUpdater
{
    public class UpdaterServer : IDisposable
    {
        private NamedPipeServerStream _pipeServer;
        private readonly string _pipeName = "Civil3DUpdater";
        private CancellationTokenSource _cts;
        private bool _disposed;

        public void Start()
        {
            _cts = new CancellationTokenSource();
            _ = ListenAsync(_cts.Token);
        }

        public void Stop()
        {
            _cts?.Cancel();
            try { _pipeServer?.Dispose(); } catch { }
        }

        private async Task ListenAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    _pipeServer = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Message,
                        PipeOptions.Asynchronous
                    );

                    await _pipeServer.WaitForConnectionAsync(ct);
                    _ = HandleConnectionAsync(_pipeServer, ct);
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
        }

        private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
        {
            try
            {
                var buffer = new byte[8192];
                var sb = new StringBuilder();

                while (pipe.IsConnected && !ct.IsCancellationRequested)
                {
                    var bytesRead = await pipe.ReadAsync(buffer, 0, buffer.Length, ct);
                    if (bytesRead == 0) break;

                    sb.Append(Encoding.UTF8.GetString(buffer, 0, bytesRead));
                    if (sb.ToString().Contains("\n"))
                    {
                        var msg = sb.ToString().Trim();
                        sb.Clear();
                        var response = ProcessRequest(msg);
                        var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(response) + "\n");
                        await pipe.WriteAsync(bytes, 0, bytes.Length, ct);
                    }
                }
            }
            catch { }
            finally
            {
                try { if (pipe.IsConnected) pipe.Disconnect(); } catch { }
                try { pipe.Dispose(); } catch { }
            }
        }

        private object ProcessRequest(string json)
        {
            try
            {
                var req = JsonConvert.DeserializeObject<JObject>(json);
                var op = req?["op"]?.ToString()?.ToLowerInvariant();
                var payload = req?["payload"] as JObject;
                var dryRun = req?["dryRun"]?.ToObject<bool?>() ?? false;

                switch (op)
                {
                    case "ping":
                        return new { success = true, tool = "Civil3DUpdater", pipe = _pipeName };
                    case "load_dll":
                    case "netload":
                        return LoadDll(payload, dryRun);
                    default:
                        return new { success = false, message = $"Unknown op: {op}" };
                }
            }
            catch (System.Exception ex)
            {
                return new { success = false, message = ex.Message };
            }
        }

        private object LoadDll(JObject payload, bool dryRun)
        {
            var path = payload?["path"]?.ToString();
            if (string.IsNullOrWhiteSpace(path))
                return new { success = false, message = "Missing payload.path" };

            if (!path.StartsWith(@"C:\TempCivil3D\publish\", StringComparison.OrdinalIgnoreCase))
                return new { success = false, message = "Path not allowed. Use C:\\TempCivil3D\\publish\\..." };

            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };

            var cmd = $"_.NETLOAD \"{path}\"";
            if (dryRun)
                return new { success = true, message = "Dry run", command = cmd };

            doc.SendStringToExecute("^C^C ", true, false, false);
            doc.SendStringToExecute(cmd + " ", true, false, false);
            return new { success = true, message = "NETLOAD queued", path };
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();
            _disposed = true;
        }
    }

    public class Plugin : IExtensionApplication
    {
        private static UpdaterServer _server;

        public void Initialize()
        {
            _server = new UpdaterServer();
            _server.Start();
        }

        public void Terminate()
        {
            _server?.Dispose();
        }
    }
}
