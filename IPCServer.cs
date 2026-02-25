using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Civil3DIPCBridge
{
    public class IPCServer : IDisposable
    {
        private NamedPipeServerStream _pipeServer;
        private readonly string _pipeName = "Civil3DIPCBridge";
        private CancellationTokenSource _cts;
        private bool _disposed;
        private readonly string _logPath;

        public IPCServer()
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _logPath = Path.Combine(appData, "Civil3DIPCBridge", "ipc_log.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath));
        }

        public void Start()
        {
            _cts = new CancellationTokenSource();
            _ = ListenAsync(_cts.Token);
            Log("INFO", "IPC server started");
        }

        public void Stop()
        {
            _cts?.Cancel();
            try { _pipeServer?.Dispose(); } catch { }
            Log("INFO", "IPC server stopped");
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
                catch (System.Exception ex) { Log("ERROR", $"Listen: {ex.Message}"); }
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
                        var resp = ProcessRequest(msg);
                        var respBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(resp) + "\n");
                        await pipe.WriteAsync(respBytes, 0, respBytes.Length, ct);
                    }
                }
            }
            catch (System.Exception ex) { Log("ERROR", $"Connection: {ex.Message}"); }
            finally { try { if (pipe.IsConnected) pipe.Disconnect(); } catch { } try { pipe.Dispose(); } catch { } }
        }

        private object ProcessRequest(string json)
        {
            try
            {
                var req = JsonConvert.DeserializeObject<JObject>(json);
                var op = req?["op"]?.ToString()?.ToLowerInvariant();
                var payload = req?["payload"] as JObject;
                var dryRun = req?["dryRun"]?.ToObject<bool?>() ?? false;
                Log("REQUEST", json);

                switch (op)
                {
                    case "get_context":
                    case "context":
                        return GetContext();
                    case "run_command":
                        return RunCommand(payload, dryRun);
                    case "run_script":
                        return RunScript(payload, dryRun);
                    case "run_tokens":
                        return RunTokens(payload, dryRun);
                    case "read_events":
                    case "interactive_status":
                        return ReadEvents(payload);
                    case "send_token":
                        return SendToken(payload, dryRun);
                    case "cancel_active":
                    case "force_cancel":
                        return CancelActive(dryRun);
                    case "create_layer":
                        return CreateLayer(payload, dryRun);
                    case "set_layer":
                        return SetCurrentLayer(payload, dryRun);
                    case "read_messages":
                    case "get_output":
                        return ReadMessages(payload);
                    case "get_layers":
                        return GetLayers();
                    case "get_xrefs":
                        return GetXrefs();
                    case "get_layouts":
                        return GetLayouts();
                    case "get_annotations":
                        return GetAnnotations();
                    case "get_layout_annotations":
                        return GetLayoutAnnotations(payload);
                    case "get_attributes":
                        return GetAttributes(payload);
                    case "set_attribute":
                        return SetAttribute(payload, dryRun);
                    case "get_drawing_path":
                        return GetDrawingPath();
                    case "set_text":
                        return SetText(payload, dryRun);
                    case "extract_to_file":
                        return ExtractToFile(payload, dryRun);
                    default:
                        return new { success = false, message = $"Unknown op: {op}" };
                }
            }
            catch (System.Exception ex) { Log("ERROR", ex.ToString()); return new { success = false, message = ex.Message }; }
        }

        private object GetContext()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };
            return new { success = true, drawingName = Path.GetFileName(doc.Name), activeLayer = doc.Database.Clayer.Handle.ToString() };
        }

        private object RunCommand(JObject payload, bool dryRun)
        {
            var cmd = payload?["command"]?.ToString();
            if (string.IsNullOrWhiteSpace(cmd)) return new { success = false, message = "Missing payload.command" };
            if (dryRun) return new { success = true, message = "Dry run", command = cmd };
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };
            if (!cmd.EndsWith(" ")) cmd += " ";
            doc.SendStringToExecute(cmd, true, false, false);
            return new { success = true, message = "Command queued", command = cmd };
        }

        private object RunScript(JObject payload, bool dryRun)
        {
            var script = payload?["script"]?.ToString();
            if (string.IsNullOrWhiteSpace(script)) return new { success = false, message = "Missing payload.script" };
            if (dryRun) return new { success = true, message = "Dry run", lineCount = script.Replace("\r","").Split('\n').Length };
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };
            foreach (var line in script.Replace("\r","").Split('\n'))
            {
                var cmd = line?.Trim();
                if (string.IsNullOrWhiteSpace(cmd)) continue;
                if (!cmd.EndsWith(" ")) cmd += " ";
                doc.SendStringToExecute(cmd, true, false, false);
            }
            return new { success = true, message = "Script queued" };
        }

        private object RunTokens(JObject payload, bool dryRun)
        {
            var tokens = payload?["tokens"] as JArray;
            var autoCancel = payload?["autoCancel"]?.ToObject<bool?>() ?? true;
            if (tokens == null || tokens.Count == 0) return new { success = false, message = "Missing payload.tokens[]" };
            if (dryRun) return new { success = true, message = "Dry run", tokenCount = tokens.Count };
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };
            if (autoCancel) doc.SendStringToExecute("\u0003\u0003", true, false, false);
            foreach (var t in tokens) doc.SendStringToExecute((t?.ToString() ?? "") + " ", true, false, false);
            return new { success = true, message = "Token sequence queued", tokenCount = tokens.Count };
        }

        private object ReadEvents(JObject payload)
        {
            var limit = payload?["limit"]?.ToObject<int?>() ?? 50;
            if (limit < 1) limit = 1;
            if (limit > 200) limit = 200;
            var events = BridgeState.DrainEvents(limit);
            var doc = Application.DocumentManager.MdiActiveDocument;
            var active = doc?.CommandInProgress ?? "";
            return new { success = true, isCommandActive = !string.IsNullOrWhiteSpace(active), activeCommand = active, eventCount = events.Count, events };
        }

        private object SendToken(JObject payload, bool dryRun)
        {
            var token = payload?["token"]?.ToString() ?? "";
            var withEnter = payload?["withEnter"]?.ToObject<bool?>() ?? true;
            var text = withEnter ? token + " " : token;
            if (dryRun) return new { success = true, message = "Dry run", token, withEnter };
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };
            doc.SendStringToExecute(text, true, false, false);
            return new { success = true, message = "Token queued", token, withEnter };
        }

        private object CancelActive(bool dryRun)
        {
            if (dryRun) return new { success = true, message = "Dry run", command = "ESC" };
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };
            doc.SendStringToExecute("\u001b", true, false, false);
            return new { success = true, message = "ESC queued" };
        }

        private object CreateLayer(JObject payload, bool dryRun)
        {
            var name = payload?["name"]?.ToString() ?? "ATLAS_LAYER";
            var color = payload?["color"]?.ToString() ?? "1";
            if (dryRun) return new { success = true, message = "Dry run", name, color };
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };
            var script = $"_-LAYER M {name} C {color} {name} ";
            doc.SendStringToExecute(script, true, false, false);
            return new { success = true, message = $"Layer '{name}' queued", name, color };
        }

        private object SetCurrentLayer(JObject payload, bool dryRun)
        {
            var name = payload?["name"]?.ToString() ?? "0";
            if (dryRun) return new { success = true, message = "Dry run", name };
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };
            var script = $"-LAYER S {name} ";
            doc.SendStringToExecute(script, true, false, false);
            return new { success = true, message = $"Set layer '{name}' queued", name };
        }

        private object ReadMessages(JObject payload)
        {
            var limit = payload?["limit"]?.ToObject<int?>() ?? 50;
            if (limit < 1) limit = 1;
            if (limit > 200) limit = 200;
            var messages = BridgeState.DrainMessages(limit);
            return new { success = true, messageCount = messages.Count, messages };
        }

        private object GetLayers()
        {
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return new { success = false, message = "No active document" };
                var db = doc.Database;
                var layers = new List<object>();
                
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    foreach (var layerId in lt)
                    {
                        var layer = (LayerTableRecord)tr.GetObject(layerId, OpenMode.ForRead);
                        layers.Add(new {
                            name = layer.Name,
                            handle = layer.Handle.ToString(),
                            
                            
                            color = layer.Color.ColorValue.Name
                        });
                    }
                    tr.Commit();
                }
                return new { success = true, layerCount = layers.Count, layers };
            }
            catch (System.Exception ex) { return new { success = false, message = ex.Message }; }
        }

        private object GetXrefs()
        {
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return new { success = false, message = "No active document" };
                var db = doc.Database;
                var xrefs = new List<object>();
                
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (var blockId in bt)
                    {
                        var block = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead);
                        if (block.IsFromExternalReference)
                        {
                            xrefs.Add(new {
                                name = block.Name,
                                path = block.PathName,
                                handle = block.Handle.ToString()
                            });
                        }
                    }
                    tr.Commit();
                }
                return new { success = true, xrefCount = xrefs.Count, xrefs };
            }
            catch (System.Exception ex) { return new { success = false, message = ex.Message }; }
        }

        private object ExtractToFile(JObject payload, bool dryRun)
        {
            var format = payload?["format"]?.ToString() ?? "json";
            var outputPath = payload?["outputPath"]?.ToString();
            
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                outputPath = Path.Combine(appData, "Civil3DIPCBridge", $"extract_{DateTime.Now:yyyyMMdd_HHmmss}.{format}");
            }
            
            if (dryRun) return new { success = true, message = "Dry run", outputPath };
            
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return new { success = false, message = "No active document" };
                
                // Extract layers to JSON
                var layers = new List<object>();
                var db = doc.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    foreach (var layerId in lt)
                    {
                        var layer = (LayerTableRecord)tr.GetObject(layerId, OpenMode.ForRead);
                        layers.Add(new {
                            name = layer.Name,
                            handle = layer.Handle.ToString(),
                            
                            
                            color = layer.Color.ColorValue.Name
                        });
                    }
                    tr.Commit();
                }
                
                var json = JsonConvert.SerializeObject(new {
                    drawingName = Path.GetFileName(doc.Name),
                    extractedAt = DateTime.UtcNow.ToString("o"),
                    layers = layers
                }, Formatting.Indented);
                
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
                File.WriteAllText(outputPath, json);
                
                return new { success = true, message = "Extracted to file", outputPath, layerCount = layers.Count };
            }
            catch (System.Exception ex) { return new { success = false, message = ex.Message }; }
        }

        
        private object GetAnnotations()
        {
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return new { success = false, message = "No active document" };
                var db = doc.Database;
                var annotations = new List<object>();
                
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    var modelSpace = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    
                    foreach (ObjectId objId in modelSpace)
                    {
                        string className = objId.ObjectClass.Name;
                        if (className == "AcDbText" || className == "AcDbMText")
                        {
                            var ent = (Entity)tr.GetObject(objId, OpenMode.ForRead);
                            string text = "";
                            if (ent is DBText dbText) text = dbText.TextString;
                            else if (ent is MText mText) text = mText.Contents;
                            
                            if (!string.IsNullOrWhiteSpace(text) && text.Length > 2)
                            {
                                annotations.Add(new {
                                    type = className,
                                    layer = ent.Layer,
                                    text = text.Length > 150 ? text.Substring(0,150) + "..." : text
                                });
                            }
                        }
                    }
                    tr.Commit();
                }
                return new { success = true, annotationCount = annotations.Count, annotations = annotations.ToArray() };
            }
            catch (System.Exception ex) { return new { success = false, message = ex.Message }; }
        }


        private object GetLayouts()
        {
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return new { success = false, message = "No active document" };
                var db = doc.Database;
                var layouts = new List<object>();
                
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                    foreach (var entry in dict)
                    {
                        var lo = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                        layouts.Add(new { name = entry.Key, tabOrder = lo.TabOrder });
                    }
                    tr.Commit();
                }
                return new { success = true, layoutCount = layouts.Count, layouts = layouts.ToArray() };
            }
            catch (System.Exception ex) { return new { success = false, message = ex.Message }; }
        }


        private object SetText(JObject payload, bool dryRun)
        {
            try
            {
                var handle = payload?["handle"]?.ToString();
                var newText = payload?["text"]?.ToString();
                var layout = payload?["layout"]?.ToString();
                var matchText = payload?["match"]?.ToString();

                if (string.IsNullOrWhiteSpace(newText))
                    return new { success = false, message = "Missing payload.text" };
                if (string.IsNullOrWhiteSpace(handle) && string.IsNullOrWhiteSpace(matchText))
                    return new { success = false, message = "Provide payload.handle or payload.match" };

                if (dryRun)
                    return new { success = true, message = "Dry run", handle, newText };

                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return new { success = false, message = "No active document" };
                var db = doc.Database;
                int updated = 0;

                using (var tr = db.TransactionManager.StartTransaction())
                {
                    // Determine which block table record(s) to search
                    var recordIds = new List<ObjectId>();

                    if (!string.IsNullOrWhiteSpace(layout))
                    {
                        // Search specific layout
                        var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                        if (dict.Contains(layout))
                        {
                            var lo = (Layout)tr.GetObject(dict.GetAt(layout), OpenMode.ForRead);
                            recordIds.Add(lo.BlockTableRecordId);
                        }
                    }
                    else
                    {
                        // Search model space and all layouts
                        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        recordIds.Add(bt[BlockTableRecord.ModelSpace]);
                        var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                        foreach (var entry in dict)
                        {
                            var lo = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                            if (entry.Key != "Model") recordIds.Add(lo.BlockTableRecordId);
                        }
                    }

                    foreach (var recordId in recordIds)
                    {
                        var btr = (BlockTableRecord)tr.GetObject(recordId, OpenMode.ForRead);
                        foreach (ObjectId id in btr)
                        {
                            var cls = id.ObjectClass.Name;
                            if (cls != "AcDbText" && cls != "AcDbMText") continue;

                            var ent = (Entity)tr.GetObject(id, OpenMode.ForRead);

                            // Match by handle or by text content
                            bool matches = false;
                            if (!string.IsNullOrWhiteSpace(handle))
                                matches = id.Handle.ToString() == handle;
                            else if (!string.IsNullOrWhiteSpace(matchText))
                            {
                                string current = ent is DBText dt2 ? dt2.TextString : ((MText)ent).Contents;
                                matches = current.Contains(matchText);
                            }

                            if (!matches) continue;

                            ent = (Entity)tr.GetObject(id, OpenMode.ForWrite);
                            if (ent is DBText dbText) dbText.TextString = newText;
                            else if (ent is MText mText) mText.Contents = newText;
                            updated++;
                        }
                    }
                    tr.Commit();
                }
                return new { success = true, updated, message = $"Updated {updated} text entity(ies)" };
            }
            catch (System.Exception ex) { return new { success = false, message = ex.Message }; }
        }

        private object GetDrawingPath()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new { success = false, message = "No active document" };
            return new { success = true, drawingName = Path.GetFileName(doc.Name), drawingPath = doc.Name };
        }

        private object GetLayoutAnnotations(JObject payload)
        {
            try
            {
                var layoutName = payload?["layout"]?.ToString() ?? "Model";
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return new { success = false, message = "No active document" };
                var db = doc.Database;
                var results = new List<object>();

                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                    if (!dict.Contains(layoutName))
                        return new { success = false, message = $"Layout '{layoutName}' not found" };

                    var lo = (Layout)tr.GetObject(dict.GetAt(layoutName), OpenMode.ForRead);
                    var btr = (BlockTableRecord)tr.GetObject(lo.BlockTableRecordId, OpenMode.ForRead);

                    foreach (ObjectId id in btr)
                    {
                        var cls = id.ObjectClass.Name;
                        if (cls == "AcDbText" || cls == "AcDbMText")
                        {
                            var ent = (Entity)tr.GetObject(id, OpenMode.ForRead);
                            string text = ent is DBText dt ? dt.TextString : ((MText)ent).Contents;
                            if (!string.IsNullOrWhiteSpace(text))
                                results.Add(new {
                                    layer = ent.Layer,
                                    type = cls,
                                    text = text
                                });
                        }
                    }
                    tr.Commit();
                }
                return new { success = true, layout = layoutName, count = results.Count, annotations = results };
            }
            catch (System.Exception ex) { return new { success = false, message = ex.Message }; }
        }

        private object GetAttributes(JObject payload)
        {
            try
            {
                var blockFilter = payload?["block"]?.ToString();
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return new { success = false, message = "No active document" };
                var db = doc.Database;
                var results = new List<object>();

                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (var blockId in bt)
                    {
                        var btr = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead);
                        foreach (ObjectId id in btr)
                        {
                            if (id.ObjectClass.Name != "AcDbBlockReference") continue;
                            var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                            if (blockFilter != null && !br.Name.Contains(blockFilter)) continue;
                            if (br.AttributeCollection.Count == 0) continue;

                            var attrs = new System.Collections.Generic.Dictionary<string, string>();
                            foreach (ObjectId attId in br.AttributeCollection)
                            {
                                var att = (AttributeReference)tr.GetObject(attId, OpenMode.ForRead);
                                if (!string.IsNullOrWhiteSpace(att.TextString))
                                    attrs[att.Tag] = att.TextString;
                            }
                            if (attrs.Count > 0)
                                results.Add(new { block = br.Name, layer = br.Layer, attributes = attrs });
                        }
                    }
                    tr.Commit();
                }
                return new { success = true, count = results.Count, blocks = results };
            }
            catch (System.Exception ex) { return new { success = false, message = ex.Message }; }
        }

        private object SetAttribute(JObject payload, bool dryRun)
        {
            try
            {
                var blockFilter = payload?["block"]?.ToString();
                var tag = payload?["tag"]?.ToString();
                var value = payload?["value"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(tag))
                    return new { success = false, message = "Missing payload.tag" };
                if (dryRun)
                    return new { success = true, message = "Dry run", block = blockFilter, tag, value };

                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return new { success = false, message = "No active document" };
                var db = doc.Database;
                int updated = 0;

                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (var blockId in bt)
                    {
                        var btr = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead);
                        foreach (ObjectId id in btr)
                        {
                            if (id.ObjectClass.Name != "AcDbBlockReference") continue;
                            var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                            if (blockFilter != null && !br.Name.Contains(blockFilter)) continue;

                            foreach (ObjectId attId in br.AttributeCollection)
                            {
                                var att = (AttributeReference)tr.GetObject(attId, OpenMode.ForWrite);
                                if (att.Tag == tag) { att.TextString = value; updated++; }
                            }
                        }
                    }
                    tr.Commit();
                }
                return new { success = true, updated, tag, value };
            }
            catch (System.Exception ex) { return new { success = false, message = ex.Message }; }
        }

    private void Log(string level, string message)
        {
            try
            {
                var entry = JsonConvert.SerializeObject(new { timestamp = DateTime.UtcNow.ToString("o"), level, message });
                File.AppendAllText(_logPath, entry + "\n");
            }
            catch { }
        }

        public void Dispose() { if (!_disposed) { Stop(); _disposed = true; } }
    }

    public static class BridgeState
    {
        private static readonly ConcurrentQueue<JObject> _events = new ConcurrentQueue<JObject>();
        private static readonly ConcurrentQueue<string> _messages = new ConcurrentQueue<string>();
        public static bool IsCommandActive { get; private set; }
        public static string ActiveCommand { get; private set; } = "";

        public static void Enqueue(string type, string command = "", string message = "")
        {
            var evt = new JObject { ["ts"] = DateTime.UtcNow.ToString("o"), ["type"] = type, ["command"] = command ?? "", ["message"] = message ?? "" };
            _events.Enqueue(evt);
            while (_events.Count > 500 && _events.TryDequeue(out _)) { }
        }

        public static void EnqueueMessage(string msg)
        {
            if (string.IsNullOrWhiteSpace(msg)) return;
            _messages.Enqueue(msg);
            while (_messages.Count > 200 && _messages.TryDequeue(out _)) { }
        }

        public static System.Collections.Generic.List<JObject> DrainEvents(int limit)
        {
            var list = new System.Collections.Generic.List<JObject>();
            while (list.Count < limit && _events.TryDequeue(out var evt)) list.Add(evt);
            return list;
        }

        public static System.Collections.Generic.List<string> DrainMessages(int limit)
        {
            var list = new System.Collections.Generic.List<string>();
            while (list.Count < limit && _messages.TryDequeue(out var msg)) list.Add(msg);
            return list;
        }

        public static void CommandStarted(string cmd) { IsCommandActive = true; ActiveCommand = cmd ?? ""; Enqueue("command_started", ActiveCommand, ""); }
        public static void CommandEnded(string cmd, string status) { IsCommandActive = false; ActiveCommand = ""; Enqueue(status, cmd ?? "", ""); }
    }

    public class Plugin : IExtensionApplication
    {
        private static IPCServer _server;

        private void HookDocument(Document doc)
        {
            if (doc == null) return;
            doc.CommandWillStart += (s, e) => BridgeState.CommandStarted(e.GlobalCommandName);
            doc.CommandEnded += (s, e) => BridgeState.CommandEnded(e.GlobalCommandName, "command_ended");
            doc.CommandCancelled += (s, e) => BridgeState.CommandEnded(e.GlobalCommandName, "command_cancelled");
            doc.CommandFailed += (s, e) => BridgeState.CommandEnded(e.GlobalCommandName, "command_failed");
            // doc.Editor.MessagePosted += (s, e) => BridgeState.EnqueueMessage(e.Message); // Not available in this API version
        }

        public void Initialize()
        {
            try
            {
                _server = new IPCServer();
                _server.Start();
                var dm = Application.DocumentManager;
                foreach (Document d in dm) HookDocument(d);
                dm.DocumentCreated += (s, e) => HookDocument(e.Document);
                BridgeState.Enqueue("bridge_initialized", message: "Civil3DIPCBridge ready");
            }
            catch { }
        }

        public void Terminate() { _server?.Dispose(); }
    }
}
