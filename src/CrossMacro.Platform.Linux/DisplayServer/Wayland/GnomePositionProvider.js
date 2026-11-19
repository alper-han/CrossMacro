import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import Clutter from 'gi://Clutter';
import Shell from 'gi://Shell';
import Meta from 'gi://Meta';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

const MouseInterface = `
<node>
  <interface name="io.github.alper_han.crossmacro.Tracker">
    <method name="GetPosition">
      <arg type="i" direction="out" name="x"/>
      <arg type="i" direction="out" name="y"/>
    </method>
    <signal name="PositionChanged">
      <arg type="i" name="x"/>
      <arg type="i" name="y"/>
    </signal>
    <method name="GetResolution">
      <arg type="i" direction="out" name="width"/>
      <arg type="i" direction="out" name="height"/>
    </method>
    <method name="CaptureArea">
      <arg type="i" direction="in" name="x"/>
      <arg type="i" direction="in" name="y"/>
      <arg type="i" direction="in" name="width"/>
      <arg type="i" direction="in" name="height"/>
      <arg type="s" direction="out" name="base64Data"/>
      <arg type="i" direction="out" name="stride"/>
      <arg type="b" direction="out" name="hasAlpha"/>
    </method>
    <method name="GetWindows">
      <arg type="s" direction="out" name="json"/>
    </method>
    <method name="GetActiveWindow">
      <arg type="s" direction="out" name="json"/>
    </method>
    <method name="FocusWindow">
      <arg type="s" direction="in" name="address"/>
      <arg type="b" direction="out" name="success"/>
    </method>
    <method name="CloseWindow">
      <arg type="s" direction="in" name="address"/>
      <arg type="b" direction="out" name="success"/>
    </method>
    <method name="MoveActiveWindow">
      <arg type="i" direction="in" name="x"/>
      <arg type="i" direction="in" name="y"/>
      <arg type="b" direction="out" name="success"/>
    </method>
    <method name="ResizeActiveWindow">
      <arg type="i" direction="in" name="width"/>
      <arg type="i" direction="in" name="height"/>
      <arg type="b" direction="out" name="success"/>
    </method>
    <method name="MaximizeActiveWindow">
      <arg type="b" direction="out" name="success"/>
    </method>
    <method name="FullscreenActiveWindow">
      <arg type="b" direction="out" name="success"/>
    </method>
    <method name="CenterActiveWindow">
      <arg type="b" direction="out" name="success"/>
    </method>
    <method name="GetActiveWorkspace">
      <arg type="s" direction="out" name="name"/>
    </method>
    <method name="SwitchWorkspace">
      <arg type="s" direction="in" name="name"/>
      <arg type="b" direction="out" name="success"/>
    </method>
    <method name="MoveActiveWindowToWorkspace">
      <arg type="s" direction="in" name="name"/>
      <arg type="b" direction="out" name="success"/>
    </method>
    <method name="MoveWindowToWorkspaceByAddress">
      <arg type="s" direction="in" name="address"/>
      <arg type="s" direction="in" name="name"/>
      <arg type="b" direction="out" name="success"/>
    </method>
  </interface>
</node>`;

// Callers are authenticated by the process behind the D-Bus sender. CrossMacro writes the
// canonical path of its own executable into <extension dir>/allowed-clients (one absolute path per
// line); Flatpak builds are recognised by the app id in the sandbox's /.flatpak-info instead,
// because the executable path inside the sandbox is meaningless on the host.
const ALLOWED_CLIENTS_FILE = 'allowed-clients';
const FLATPAK_APP_ID = 'io.github.alper_han.crossmacro';
const ERROR_ACCESS_DENIED = 'io.github.alper_han.crossmacro.Tracker.Error.AccessDenied';
const ERROR_FAILED = 'io.github.alper_han.crossmacro.Tracker.Error.Failed';
const MAX_TRACKED_SENDERS = 64;

function normalizeExecutablePath(path) {
    // /proc/<pid>/exe appends " (deleted)" when the binary was replaced while running (updates).
    return path.replace(/ \(deleted\)$/, '');
}

function parseAllowedClients(text) {
    return new Set(
        text.split('\n')
            .map(line => normalizeExecutablePath(line.trim()))
            .filter(line => line.startsWith('/'))
    );
}

function readFlatpakApplicationName(text) {
    let inApplication = false;
    for (const rawLine of text.split('\n')) {
        const line = rawLine.trim();
        if (line.startsWith('[')) {
            inApplication = line === '[Application]';
            continue;
        }

        if (inApplication) {
            const match = /^name\s*=\s*(.*)$/.exec(line);
            if (match) {
                return match[1].trim();
            }
        }
    }

    return null;
}

export default class CrossMacroExtension extends Extension {
    enable() {
        this._authorizedSenders = new Set();
        this._deniedSenders = new Set();
        this._allowedClients = this._loadAllowedClients();
        this._nameWatchId = Gio.DBus.session.signal_subscribe(
            'org.freedesktop.DBus',
            'org.freedesktop.DBus',
            'NameOwnerChanged',
            '/org/freedesktop/DBus',
            null,
            Gio.DBusSignalFlags.NONE,
            (_connection, _sender, _path, _iface, _signal, parameters) => {
                const [name, _oldOwner, newOwner] = parameters.deepUnpack();
                if (name.startsWith(':') && newOwner === '') {
                    this._authorizedSenders.delete(name);
                    this._deniedSenders.delete(name);
                }
            }
        );

        this._dbusImpl = Gio.DBusExportedObject.wrapJSObject(MouseInterface, this);
        this._dbusImpl.export(Gio.DBus.session, '/io/github/alper_han/crossmacro/Tracker');

        this._lastPointerX = null;
        this._lastPointerY = null;
        this._capturedEventId = global.stage.connect('captured-event', (_actor, event) => {
            if (event.type() === Clutter.EventType.MOTION) {
                let [x, y] = event.get_coords();
                this._publishPosition(Math.floor(x), Math.floor(y));
            }

            return Clutter.EVENT_PROPAGATE;
        });

        this._nameOwnerId = Gio.DBus.session.own_name(
            'io.github.alper_han.crossmacro.Tracker',
            Gio.BusNameOwnerFlags.NONE,
            null,
            null
        );
    }

    disable() {
        if (this._capturedEventId) {
            global.stage.disconnect(this._capturedEventId);
            this._capturedEventId = null;
        }

        if (this._dbusImpl) {
            this._dbusImpl.unexport();
            this._dbusImpl = null;
        }

        if (this._nameOwnerId) {
            Gio.DBus.session.unown_name(this._nameOwnerId);
            this._nameOwnerId = null;
        }

        if (this._nameWatchId) {
            Gio.DBus.session.signal_unsubscribe(this._nameWatchId);
            this._nameWatchId = null;
        }

        this._authorizedSenders = null;
        this._deniedSenders = null;
        this._allowedClients = null;
    }

    _loadAllowedClients() {
        try {
            const [ok, bytes] = GLib.file_get_contents(GLib.build_filenamev([this.path, ALLOWED_CLIENTS_FILE]));
            return ok ? parseAllowedClients(new TextDecoder().decode(bytes)) : new Set();
        } catch (_error) {
            // Missing or unreadable list: nobody but a Flatpak CrossMacro is authorized.
            return new Set();
        }
    }

    _getSenderPid(sender) {
        return new Promise((resolve, reject) => {
            Gio.DBus.session.call(
                'org.freedesktop.DBus',
                '/org/freedesktop/DBus',
                'org.freedesktop.DBus',
                'GetConnectionUnixProcessID',
                new GLib.Variant('(s)', [sender]),
                new GLib.VariantType('(u)'),
                Gio.DBusCallFlags.NONE,
                -1,
                null,
                (connection, result) => {
                    try {
                        const [pid] = connection.call_finish(result).deepUnpack();
                        resolve(pid);
                    } catch (error) {
                        reject(error);
                    }
                }
            );
        });
    }

    // Sandboxed callers reach the bus through xdg-dbus-proxy, which runs with the app's
    // /.flatpak-info (read-only, written by Flatpak), so the reported pid identifies the app.
    _isCrossMacroFlatpak(pid) {
        try {
            const [ok, bytes] = GLib.file_get_contents(`/proc/${pid}/root/.flatpak-info`);
            return ok && readFlatpakApplicationName(new TextDecoder().decode(bytes)) === FLATPAK_APP_ID;
        } catch (_error) {
            return false;
        }
    }

    _readExecutable(pid) {
        try {
            return normalizeExecutablePath(GLib.file_read_link(`/proc/${pid}/exe`));
        } catch (_error) {
            return null;
        }
    }

    _isAllowedProcess(pid) {
        if (this._isCrossMacroFlatpak(pid)) {
            return true;
        }

        const exe = this._readExecutable(pid);
        if (exe === null) {
            return false;
        }

        if (this._allowedClients.has(exe)) {
            return true;
        }

        // CrossMacro may have registered a new install path since enable(); re-read once per failure.
        this._allowedClients = this._loadAllowedClients();
        return this._allowedClients.has(exe);
    }

    async _isAuthorized(sender) {
        if (!sender || !this._authorizedSenders) {
            return false;
        }

        if (this._authorizedSenders.has(sender)) {
            return true;
        }

        let pid;
        try {
            pid = await this._getSenderPid(sender);
        } catch (_error) {
            return false;
        }

        // The extension may have been disabled while the bus call was in flight.
        if (!this._authorizedSenders) {
            return false;
        }

        if (this._isAllowedProcess(pid)) {
            if (this._authorizedSenders.size >= MAX_TRACKED_SENDERS) {
                this._authorizedSenders.clear();
            }

            this._authorizedSenders.add(sender);
            return true;
        }

        if (!this._deniedSenders.has(sender)) {
            if (this._deniedSenders.size >= MAX_TRACKED_SENDERS) {
                this._deniedSenders.clear();
            }

            this._deniedSenders.add(sender);
            console.warn(`CrossMacroExtension: denied D-Bus caller ${sender} (pid ${pid}, exe ${this._readExecutable(pid) ?? 'unknown'})`);
        }

        return false;
    }

    // Every exported method is the <Name>Async(parameters, invocation) form, answered here:
    // GJS prefers a handler named like the method over <Name>Async and only the newest GJS
    // understands a promise-returning one, so the invocation is the portable contract.
    // `handler` returns the out-argument array for `signature` (or a promise of it).
    _respond(invocation, signature, handler) {
        this._isAuthorized(invocation.get_sender()).then(
            authorized => {
                if (!authorized) {
                    invocation.return_dbus_error(ERROR_ACCESS_DENIED, 'Caller is not an authorized CrossMacro client');
                    return null;
                }

                return Promise.resolve().then(handler).then(
                    result => invocation.return_value(new GLib.Variant(signature, result)),
                    error => {
                        console.error('CrossMacroExtension: method call failed:', error);
                        invocation.return_dbus_error(ERROR_FAILED, String(error?.message ?? error));
                    }
                );
            }
        );
    }

    GetPositionAsync(_parameters, invocation) {
        this._respond(invocation, '(ii)', () => {
            let [x, y, _mask] = global.get_pointer();
            return [x, y];
        });
    }

    _publishPosition(x, y) {
        if (!this._dbusImpl || (x === this._lastPointerX && y === this._lastPointerY)) {
            return;
        }

        this._lastPointerX = x;
        this._lastPointerY = y;
        // Broadcast: only pointer coordinates leak, and on Flatpak the bus proxy already hides it
        // from apps without talk access to this name.
        this._dbusImpl.emit_signal(
            'PositionChanged',
            new GLib.Variant('(ii)', [x, y])
        );
    }

    GetResolutionAsync(_parameters, invocation) {
        this._respond(invocation, '(ii)', () => [global.stage.get_width(), global.stage.get_height()]);
    }

    CaptureAreaAsync(parameters, invocation) {
        const [x, y, width, height] = parameters;
        this._respond(invocation, '(sib)', () => this._captureArea(x, y, width, height));
    }

    async _captureArea(x, y, width, height) {
        let shooter = new Shell.Screenshot();
        let [content, scale] = await shooter.screenshot_stage_to_content();
        let texture = content.get_texture();
        let stream = Gio.MemoryOutputStream.new_resizable();
        let pixbuf = await Shell.Screenshot.composite_to_stream(
            texture, x, y, width, height,
            scale, null, 0, 0, 1.0, stream
        );
        stream.close(null);
        let pixels = pixbuf.get_pixels();
        let base64 = GLib.base64_encode(pixels);
        return [base64, pixbuf.get_rowstride(), pixbuf.get_has_alpha()];
    }

    _listWindows() {
        return global.get_window_actors()
            .map(a => a.meta_window)
            .filter(w => w && !w.is_override_redirect() && w.get_window_type() !== Meta.WindowType.DESKTOP);
    }
    
    _windowToJson(w) {
        if (!w) return null;
        let rect = w.get_frame_rect();
        let ws = w.get_workspace();
        
        let isMax = false;
        if (w.get_maximized) {
            isMax = w.get_maximized() === 3;
        } else if (w.is_maximized) {
            isMax = w.is_maximized();
        } else {
            isMax = w.maximized_horizontally && w.maximized_vertically;
        }

        let title = "";
        try { title = w.get_title() || ""; } catch (e) { /* Empty */ }
        
        let wmClass = "";
        try { wmClass = w.get_wm_class_instance() || w.get_wm_class() || ""; } catch (e) { /* Empty */ }

        return {
            Address: w.get_id().toString(),
            IsMaximized: isMax,
            Title: title,
            Class: wmClass,
            Pid: w.get_pid() || 0,
            Workspace: ws ? ws.index().toString() : "",
            IsFocused: w.has_focus(),
            IsFullscreen: w.is_fullscreen(),
            IsFloating: true,
            IsPinned: w.is_on_all_workspaces(),
            IsHidden: w.minimized,
            X: rect.x,
            Y: rect.y,
            Width: rect.width,
            Height: rect.height
        };
    }

    GetWindowsAsync(_parameters, invocation) {
        this._respond(invocation, '(s)', () => {
            let wins = this._listWindows().map(w => this._windowToJson(w)).filter(w => w !== null);
            return [JSON.stringify(wins)];
        });
    }

    GetActiveWindowAsync(_parameters, invocation) {
        this._respond(invocation, '(s)', () => {
            let w = global.display.focus_window;
            return [w ? JSON.stringify(this._windowToJson(w)) : "null"];
        });
    }

    FocusWindowAsync(parameters, invocation) {
        const [address] = parameters;
        this._respond(invocation, '(b)', () => [this._focusWindow(address)]);
    }

    _focusWindow(address) {
        let id = Number(address);
        let w = this._listWindows().find(win => win.get_id() === id);
        if (w) {
            if (w.minimized && typeof w.unminimize === 'function') w.unminimize();
            w.activate(global.get_current_time());
            return true;
        }
        return false;
    }

    CloseWindowAsync(parameters, invocation) {
        const [address] = parameters;
        this._respond(invocation, '(b)', () => [this._closeWindow(address)]);
    }

    _closeWindow(address) {
        let id = Number(address);
        let w = this._listWindows().find(win => win.get_id() === id);
        if (w) {
            w.delete(global.get_current_time());
            return true;
        }
        return false;
    }
    
    MoveActiveWindowAsync(parameters, invocation) {
        const [x, y] = parameters;
        this._respond(invocation, '(b)', () => [this._moveActiveWindow(x, y)]);
    }

    _moveActiveWindow(x, y) {
        let w = global.display.focus_window;
        if (w) {
            let rect = w.get_frame_rect();
            w.move_resize_frame(true, x, y, rect.width, rect.height);
            return true;
        }
        return false;
    }

    ResizeActiveWindowAsync(parameters, invocation) {
        const [width, height] = parameters;
        this._respond(invocation, '(b)', () => [this._resizeActiveWindow(width, height)]);
    }

    _resizeActiveWindow(width, height) {
        let w = global.display.focus_window;
        if (w) {
            let rect = w.get_frame_rect();
            w.move_resize_frame(true, rect.x, rect.y, width, height);
            return true;
        }
        return false;
    }

    MaximizeActiveWindowAsync(_parameters, invocation) {
        this._respond(invocation, '(b)', () => [this._maximizeActiveWindow()]);
    }

    _maximizeActiveWindow() {
        let w = global.display.focus_window;
        if (w) {
            let isMax = false;
            if (w.get_maximized) {
                isMax = w.get_maximized() === 3;
            } else if (w.is_maximized) {
                isMax = w.is_maximized();
            } else {
                isMax = w.maximized_horizontally && w.maximized_vertically;
            }

            if (isMax) {
                if (w.unmaximize) {
                    if (w.unmaximize.length === 0) {
                        w.unmaximize();
                    } else {
                        w.unmaximize(3);
                    }
                }
            } else {
                if (w.maximize) {
                    if (w.maximize.length === 0) {
                        w.maximize();
                    } else {
                        w.maximize(3);
                    }
                }
            }
            return true;
        }
        return false;
    }

    FullscreenActiveWindowAsync(_parameters, invocation) {
        this._respond(invocation, '(b)', () => [this._fullscreenActiveWindow()]);
    }

    _fullscreenActiveWindow() {
        let w = global.display.focus_window;
        if (w) {
            if (w.is_fullscreen()) {
                w.unmake_fullscreen();
            } else {
                w.make_fullscreen();
            }
            return true;
        }
        return false;
    }

    CenterActiveWindowAsync(_parameters, invocation) {
        this._respond(invocation, '(b)', () => [this._centerActiveWindow()]);
    }

    _centerActiveWindow() {
        let w = global.display.focus_window;
        if (w) {
            let monitorIndex = w.get_monitor();
            let ws = w.get_workspace();
            let workArea;
            if (ws && ws.get_work_area_for_monitor) {
                workArea = ws.get_work_area_for_monitor(monitorIndex);
            } else {
                workArea = global.display.get_monitor_geometry(monitorIndex);
            }
            
            let rect = w.get_frame_rect();
            let targetX = workArea.x + Math.floor((workArea.width - rect.width) / 2);
            let targetY = workArea.y + Math.floor((workArea.height - rect.height) / 2);
            
            w.move_resize_frame(true, targetX, targetY, rect.width, rect.height);
            return true;
        }
        return false;
    }

    GetActiveWorkspaceAsync(_parameters, invocation) {
        this._respond(invocation, '(s)', () => {
            let ws = global.workspace_manager.get_active_workspace();
            return [ws ? ws.index().toString() : ""];
        });
    }

    SwitchWorkspaceAsync(parameters, invocation) {
        const [name] = parameters;
        this._respond(invocation, '(b)', () => [this._switchWorkspace(name)]);
    }

    _switchWorkspace(name) {
        let index = Number(name);
        if (isNaN(index)) return false;
        let ws = global.workspace_manager.get_workspace_by_index(index);
        if (ws) {
            ws.activate(global.get_current_time());
            return true;
        }
        return false;
    }

    MoveActiveWindowToWorkspaceAsync(parameters, invocation) {
        const [name] = parameters;
        this._respond(invocation, '(b)', () => [this._moveActiveWindowToWorkspace(name)]);
    }

    _moveActiveWindowToWorkspace(name) {
        let index = Number(name);
        if (isNaN(index)) return false;
        let w = global.display.focus_window;
        let ws = global.workspace_manager.get_workspace_by_index(index);
        if (w && ws) {
            w.change_workspace(ws);
            return true;
        }
        return false;
    }

    MoveWindowToWorkspaceByAddressAsync(parameters, invocation) {
        const [address, name] = parameters;
        this._respond(invocation, '(b)', () => [this._moveWindowToWorkspaceByAddress(address, name)]);
    }

    _moveWindowToWorkspaceByAddress(address, name) {
        let id = Number(address);
        let index = Number(name);
        if (isNaN(index)) return false;
        let w = this._listWindows().find(win => win.get_id() === id);
        let ws = global.workspace_manager.get_workspace_by_index(index);
        if (w && ws) {
            w.change_workspace(ws);
            return true;
        }
        return false;
    }
}
