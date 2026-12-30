# Godot MCP Toolkit — wiring notes (2026-12-30)

## What it is and where it lives
- **Godot MCP Toolkit v1.1.2**, author NPGameDev, MIT licence, at `addons/godot_mcp_toolkit/`. Its `plugin.cfg` calls it a "Localhost MCP bridge so an AI coding assistant can drive the Godot 4.2+ editor."
- **Already enabled** in this project: `project.godot` lists `res://addons/godot_mcp_toolkit/plugin.cfg` under `[editor_plugins]`, plus the autoload `MCPRuntimeServer` (`res://addons/godot_mcp_toolkit/runtime/mcp_runtime_server.gd`). Nothing had to be installed.
- **No licence, account or login required.** C# projects need the Godot .NET (mono) editor build (`docs/compatibility.md`, "C# (.NET) editor requirement") — the installed 4.7.stable.mono build satisfies it, and the add-on's tested ceiling is 4.7.0 (`versioning/mcp_version_utils.gd`).

## Transport, ports, auth, discovery (from the add-on's own files)
- **Editor side = localhost WebSocket server**, not stdio. `transport/mcp_server.gd` + `transport/ws_transport.gd` bind a `TCPServer` on 127.0.0.1 and speak JSON-RPC over `WebSocketPeer`.
- **Ports** (`transport/port_config.gd`, `docs/advanced_configuration.md`): editor channel scans **6550–6560** (`GODOT_MCP_EDITOR_PORT` pins an exact port, `_MIN`/`_MAX` relocate the band); runtime channel (the running game) scans **6570–6585**; the third channel is Godot's own GDScript LSP, default **6005**, connect-pin-only via `GODOT_MCP_LSP_PORT` / `GODOT_MCP_LSP_HOST`.
- **Auth = per-session token**: a fresh 32-byte hex token is written at each server start to `user://addons/godot_mcp_toolkit/project_instance_<hash>/mcp_token` and must be the first WebSocket message (`security/auth.gd`). The bridge reads its absolute path from the registry; no manual token handling.
- **Discovery = machine-wide registry**: `%APPDATA%\godot-mcp-toolkit\projects.json` plus `entries\<hash>.json` (`registry/store/registry_paths.gd`). The bridge matches `process.cwd()` — or `GODOT_MCP_PROJECT_PATH` — against it (`docs/multi-instance.md`).
- **MCP client side = stdio Node bridge**: the add-on is only half the stack; the MCP server is the npm package `@npgamedev/godot-mcp-server`, started by the MCP client. Node.js 22+ required (Node v24.18.0 is installed).
- **The Godot editor must be running with the add-on enabled** for any tool to answer.

## The command now registered in MCode
`C:\Users\Chris\.minimax\mcp.json` (backup: `C:\Users\Chris\.minimax\mcp.json.bak-20261230-144429`), key **`godot-mcp-toolkit`**:

- `command`: `cmd`
- `args`: `["/c", "npx", "-y", "@npgamedev/godot-mcp-server@1.1.2"]`
- `env`: `GODOT_MCP_CONFIG_VERSION=1`, `npm_config_prefer_offline=true`, `GODOT_MCP_PROJECT_PATH=D:\GodotProjects\dungeons-n-academics`

Notes on the choices:
- `cmd /c npx …` is exactly what the add-on's own writer emits on Windows (`ui/mcp_json_sync.gd`: "npx is a .cmd shim that needs cmd /c"). It also sidesteps this machine's PowerShell execution policy, which blocks `npx.ps1`.
- `1.1.2` is the add-on's `COMPATIBLE_SERVER_VERSION` and is also the current npm `latest`. The project setting `mcp_toolkit/server/version="latest"` and the project's own `.mcp.json` use `@latest`; to float instead, change the last arg to `@latest` and drop `npm_config_prefer_offline`.
- `GODOT_MCP_PROJECT_PATH` makes discovery independent of the working directory MCode starts the server in (verified below).
- The existing `aseprite` entry is untouched, and the file parses as valid JSON.

## Starting the editor for live use
- During this pass the editor was **already running** (PID 53332, listening on 127.0.0.1:6550 editor channel and 127.0.0.1:6005 LSP). Nothing was started or stopped.
- To start it yourself:
  `"C:\Programs\Godot_v4.7-stable_mono_win64\Godot_v4.7-stable_mono_win64.exe" --editor --path "D:\GodotProjects\dungeons-n-academics"`
- The Output panel prints `[MCPServer] listening on 127.0.0.1:6550` (port may land anywhere in 6550–6560); the **MCP** dock in the bottom panel shows the live port and the connected peer count.
- Two editors at once: give each its own `--lsp-port` and matching `GODOT_MCP_LSP_PORT` (`docs/multi-instance.md`). Two editors on the *same* project path are not supported.
- Every run of the project opens the runtime channel (6570–6585); `GODOT_MCP_RUNTIME=0` in a run's environment keeps it off.

## Verification results (2026-12-30)
The registered entry was launched verbatim (`cmd /c npx -y @npgamedev/godot-mcp-server@1.1.2` with its env) through a Python MCP stdio client (official `mcp` SDK via `uv run --no-project --with mcp python`; nothing written to disk).

- **Handshake**: OK — server `godot-mcp-toolkit` **1.1.2**, protocol `2025-11-25`. Bridge log: `port config: editor=6550 [discovery] …` → `ws://127.0.0.1:6550 connected, authenticating…` → `authenticated (Godot 4.7.0)` → `readOnly=false tools=36`.
- **Discovery from another working directory**: a second handshake with cwd `C:\Users\Chris` also authenticated and listed the same 36 tools, so `GODOT_MCP_PROJECT_PATH` works.
- **tools/list = 36 tools**: scene_get_tree, scene_create_node, scene_delete_node, scene_create, node_get_property, node_set_property, node_get_property_list, node_set_script, control_set_layout, node_call_method, script_read, script_write, script_edit, script_check, editor_save_scene, scene_open, project_get_settings, editor_get_console, project_set_setting, folder_create, game_start, game_stop, runtime_screenshot, debugger_get_log, input_simulate, runtime_get_script_vars, execute_code, signal_list, signal_manage, node_manage, node_groups, autoload_manage, scene_query, scene_spatial_map, discover_tools, extensions_refresh.
- **One read-only call made**: `scene_get_tree {}` → success in 225 ms, returning the scene open in the editor, `res://Tests/Exploration/room_grid_editor_check.tscn` (root `RoomGridEditorCheck` → `RoomGridBuilder` → four `Node3D` rooms). No project file was modified.
- **Read-only mode** (an extra `GODOT_MCP_READ_ONLY=1` used only for this check) narrows the list to 16 tools: scene_get_tree, node_get_property, node_get_property_list, script_read, script_check, scene_open, project_get_settings, editor_get_console, runtime_screenshot, debugger_get_log, runtime_get_script_vars, signal_list, scene_query, scene_spatial_map, discover_tools, extensions_refresh.
- No game file was changed: `git status --short` shows only this notes file as new.

## What you still need to do
1. **Restart MCode** (or reconnect its MCP servers) so it picks up the new `godot-mcp-toolkit` entry — `mcp.json` is read at startup.
2. **Keep the Godot editor open with the add-on enabled** whenever you want the tools to answer; the bridge dials the editor's WebSocket port.
3. **GitHub is still not authenticated.** `gh auth status` reports account `lashwachris` with "The token in default is invalid", and `gh api user` returns HTTP 401. Run:
   `gh auth login -h github.com`
   Unauthenticated, the API still shows `werewolf-studios/dungeons-n-academics` as public with default branch `master`, but `permissions` and `viewer_permission` come back null — so token scopes, your permission level, branch creation and pull-request opening remain unproven. A new token may also need SSO authorization for the werewolf-studios org.
4. Optional safety: add `"GODOT_MCP_READ_ONLY": "1"` to the entry's `env` for supervised sessions (mutating tools are then hidden).

## Reference paths
- Add-on: `addons/godot_mcp_toolkit/` — `plugin.cfg`, `README.md`, `docs/advanced_configuration.md`, `docs/multi-instance.md`, `docs/compatibility.md`, `docs/security-recommendations.md`, `transport/mcp_server.gd`, `transport/ws_transport.gd`, `transport/port_config.gd`, `security/auth.gd`, `registry/store/registry_paths.gd`, `ui/mcp_json_sync.gd`, `.mcp.json.template`.
- Project's own client config (left untouched): `.mcp.json` at the project root.
- Registry: `%APPDATA%\godot-mcp-toolkit\projects.json`; token: `%APPDATA%\Godot\app_userdata\Dungeons N Academics\addons\godot_mcp_toolkit\project_instance_cadc799e43b7\mcp_token`.
