# Civil 3D IPC Bridge

AutoCAD/Civil 3D IPC bridge for AI agent control. Enables reading and writing to open drawings via named pipe IPC.

## What It Does

- **Read**: Layers, annotations, text, attributes, layouts, xrefs
- **Write**: Edit text, update attributes, create annotations
- **No UI required**: Direct database transactions

## Quick Start

```powershell
# Build
dotnet build Civil3DIPCBridge.csproj -c Release

# Load in Civil 3D
Command: NETLOAD
Browse to: bin\Release\net8.0-windows\Civil3DIPCBridge.dll
```

## IPC Commands

| Op | Description |
|----|-------------|
| `get_context` | Drawing name, active layer |
| `get_layers` | All layers |
| `get_annotations` | Text from model space |
| `get_layouts` | Paper space layouts |
| `get_layout_annotations` | Text from any layout |
| `get_attributes` | Block attribute values |
| `set_text` | Edit text in place |
| `set_attribute` | Update block attributes |
| `run_command` | Send AutoCAD command |
| `run_tokens` | Send token sequence |

## CLI Usage

```bash
# Send command
echo '{"op":"get_context","payload":{}}' | Civil3DIPCCLI.exe

# Or via HTTP (if enabled)
curl -X POST http://localhost:8765/ -H "Content-Type: application/json" -d '{"op":"get_context","payload":{}}'
```

## Requirements

- .NET 8.0
- Autodesk Civil 3D 2024+
- Windows

## License

MIT
