# Twisty media helper for Linux (Proton/Wine). Twisty starts it as a native Linux process because
# Windows media keys sent inside Wine never reach the desktop's media players.
# It talks MPRIS over the session D-Bus through libgio (present in the Steam runtime) via ctypes,
# so it needs nothing beyond the Python standard library.
#
# argv: <dir> <token>
#   <dir>/cmd    commands from Twisty, one per line: playpause | next | previous | quit (renamed, then read)
#   <dir>/state  written here: status, player, title, artist (one per line)
#   <dir>/alive  Twisty writes <token> here every few seconds; the helper exits once it goes stale
#                or holds another token (a newer helper took over).
import ctypes
import os
import sys
import time

DIR, TOKEN = sys.argv[1], sys.argv[2]
CMD, STATE, ALIVE = (os.path.join(DIR, n) for n in ("cmd", "state", "alive"))
PREFIX = "org.mpris.MediaPlayer2."
STALE_SECS = 20.0

P = ctypes.c_void_p
gio = ctypes.CDLL("libgio-2.0.so.0")
glib = ctypes.CDLL("libglib-2.0.so.0")
gio.g_bus_get_sync.restype = P
gio.g_bus_get_sync.argtypes = [ctypes.c_int, P, ctypes.POINTER(P)]
gio.g_dbus_connection_call_sync.restype = P
gio.g_dbus_connection_call_sync.argtypes = [P, ctypes.c_char_p, ctypes.c_char_p, ctypes.c_char_p, ctypes.c_char_p,
                                            P, P, ctypes.c_int, ctypes.c_int, P, ctypes.POINTER(P)]
glib.g_variant_new.restype = P
glib.g_variant_n_children.restype = ctypes.c_size_t
glib.g_variant_n_children.argtypes = [P]
glib.g_variant_get_child_value.restype = P
glib.g_variant_get_child_value.argtypes = [P, ctypes.c_size_t]
glib.g_variant_get_string.restype = ctypes.c_char_p
glib.g_variant_get_string.argtypes = [P, P]
glib.g_variant_get_type_string.restype = ctypes.c_char_p
glib.g_variant_get_type_string.argtypes = [P]
glib.g_variant_lookup_value.restype = P
glib.g_variant_lookup_value.argtypes = [P, ctypes.c_char_p, P]
glib.g_variant_unref.argtypes = [P]
glib.g_error_free.argtypes = [P]

err = P()
bus = gio.g_bus_get_sync(2, None, ctypes.byref(err))  # G_BUS_TYPE_SESSION
if not bus:
    sys.exit(1)


def call(dest, path, iface, method, params=None):
    e = P()
    r = gio.g_dbus_connection_call_sync(bus, dest, path, iface, method, params, None, 0, 500, None, ctypes.byref(e))
    if e:
        glib.g_error_free(e)
    return r


def text(v):
    t = glib.g_variant_get_type_string(v)
    if t == b"s":
        return glib.g_variant_get_string(v, None).decode("utf-8", "replace")
    if t == b"as":
        return ", ".join(text_at(v, i) for i in range(glib.g_variant_n_children(v)))
    return ""


def text_at(v, i):
    c = glib.g_variant_get_child_value(v, i)
    try:
        return text(c)
    finally:
        glib.g_variant_unref(c)


def lookup(d, key):
    v = glib.g_variant_lookup_value(d, key, None)
    if not v:
        return ""
    try:
        return text(v)
    finally:
        glib.g_variant_unref(v)


def players():
    r = call(b"org.freedesktop.DBus", b"/org/freedesktop/DBus", b"org.freedesktop.DBus", b"ListNames")
    if not r:
        return []
    try:
        names = text_at(r, 0).split(", ")
    finally:
        glib.g_variant_unref(r)
    return sorted(n for n in names if n.startswith(PREFIX))


def player_props(name):
    params = glib.g_variant_new(b"(s)", ctypes.c_char_p(b"org.mpris.MediaPlayer2.Player"))
    r = call(name.encode(), b"/org/mpris/MediaPlayer2", b"org.freedesktop.DBus.Properties", b"GetAll", params)
    if not r:
        return None
    try:
        props = glib.g_variant_get_child_value(r, 0)
        try:
            status = lookup(props, b"PlaybackStatus")
            meta = glib.g_variant_lookup_value(props, b"Metadata", None)
            title = artist = ""
            if meta:
                title, artist = lookup(meta, b"xesam:title"), lookup(meta, b"xesam:artist")
                glib.g_variant_unref(meta)
            return status, title, artist
        finally:
            glib.g_variant_unref(props)
    finally:
        glib.g_variant_unref(r)


current = None  # player the buttons act on: the playing one, else the last one used


def poll():
    global current
    found = {}
    for n in players():
        p = player_props(n)
        if p:
            found[n] = p
    playing = [n for n, p in found.items() if p[0] == "Playing"]
    if current in playing or (current in found and not playing):
        pass
    elif playing:
        current = playing[0]
    elif found:
        paused = [n for n, p in found.items() if p[0] == "Paused"]
        current = (paused or sorted(found))[0]
    else:
        current = None
    if current is None:
        return ("None", "", "", "")
    s, t, a = found[current]
    short = current[len(PREFIX):].split(".")[0]
    return (s or "Stopped", short, t, a)


def command(c):
    if current is None:
        return
    method = {"playpause": b"PlayPause", "next": b"Next", "previous": b"Previous"}.get(c)
    if method:
        r = call(current.encode(), b"/org/mpris/MediaPlayer2", b"org.mpris.MediaPlayer2.Player", method)
        if r:
            glib.g_variant_unref(r)


def write_state(st):
    tmp = STATE + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        f.write("\n".join(x.replace("\n", " ").replace("\r", " ") for x in st) + "\n")
    os.replace(tmp, STATE)


def alive():
    try:
        if time.time() - os.path.getmtime(ALIVE) > STALE_SECS:
            return False
        with open(ALIVE, encoding="utf-8") as f:
            return f.read().strip() == TOKEN
    except OSError:
        return False


last, next_poll, next_write = None, 0.0, 0.0
while alive():
    work = CMD + ".work"
    try:
        os.replace(CMD, work)
        with open(work, encoding="utf-8") as f:
            cmds = [l.strip() for l in f]
        os.remove(work)
    except OSError:
        cmds = []
    if "quit" in cmds:
        break
    for c in cmds:
        command(c)
    now = time.monotonic()
    if cmds or now >= next_poll:
        if cmds:
            time.sleep(0.15)  # let the player apply the change before reading it back
        st = poll()
        # Also rewrite unchanged state every few seconds: Twisty treats an old file as a dead helper.
        if st != last or now >= next_write:
            write_state(st)
            last, next_write = st, now + 5.0
        next_poll = now + 1.0
    time.sleep(0.2)
