using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using AvelisHubBL.Menu;
using MelonLoader;
using UnityEngine;

namespace AvelisHubBL.Core;

/// <summary>
/// Serves the Liquid Glass HTML dashboard (Menu/Dashboard.html) on
/// http://127.0.0.1:6720/ from inside the game. The whole UI is rendered in
/// HTML by a browser (the built-in Quest Browser works while in VR); the page
/// polls /api/state and sends commands to /api/activate. HTTP work happens on
/// a background thread; commands are queued and executed by HubRuntime.Update
/// on Unity's main thread.
/// </summary>
internal sealed class DashboardServer(HubMenu menu, MelonLogger.Instance log) : IDisposable
{
    internal const int Port = 6720;
    private const string StateMimeType = "application/json";

    private readonly ConcurrentQueue<(int Section, int Row, float? Set, string? Search)> commands = new();
    private readonly ConcurrentQueue<string> themeCommands = new();
    private string stateJson = "{}";
    private string indexHtml = "";
    private HttpListener? listener;
    private Thread? worker;
    private volatile bool running;
    private float nextRefresh;
    private int builtRevision = -1;

    internal void Start()
    {
        if (running) return;
        try
        {
            indexHtml = LoadIndex();
            listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            listener.Start();
            running = true;
            worker = new Thread(ServeLoop) { IsBackground = true, Name = "AvelisDashboard" };
            worker.Start();
            log.Msg($"Avelis V2 dashboard ready: open http://127.0.0.1:{Port}/ in this device's browser (Quest Browser works in-headset).");
        }
        catch (Exception exception)
        {
            log.Warning($"Dashboard disabled ({exception.GetBaseException().Message}). The VR panel and Bone Menu still work.");
            Stop();
        }
    }

    /// <summary>Runs on Unity's main thread: executes queued commands and refreshes the cached state.</summary>
    internal void Update()
    {
        if (!running) return;
        var refreshed = false;
        while (commands.TryDequeue(out var command))
        {
            try
            {
                var sections = menu.Sections;
                if (command.Section < 0 || command.Section >= sections.Length) continue;
                var rows = sections[command.Section].Rows;
                if (command.Row < 0 || command.Row >= rows.Length) continue;
                menu.Activate(rows[command.Row], command.Set, command.Search);
                refreshed = true;
            }
            catch (Exception exception)
            {
                log.Warning($"Dashboard command failed: {exception.GetBaseException().Message}");
            }
        }
        while (themeCommands.TryDequeue(out var themeCmd))
        {
            try
            {
                var next = themeCmd == "toggle"
                    ? (menu.Settings.LightTheme.On ? "dark" : "light")
                    : (themeCmd == "light" ? "light" : "dark");
                menu.Settings.LightTheme.Value = next == "light" ? 1f : 0f;
                menu.Settings.Save();
                menu.SetStatus($"Theme: {(next == "dark" ? "Dark" : "Light")}.");
                refreshed = true;
            }
            catch (Exception exception)
            {
                log.Warning($"Dashboard theme change failed: {exception.GetBaseException().Message}");
            }
        }
        // Perf: BuildState() serialises every section/row through the
        // reflection-backed Value callbacks on the MAIN thread. It used to
        // run every 0.5s unconditionally (~2Hz hitch source). Now it only
        // runs when the menu actually changed (Revision bump) or after a
        // 1.5s idle fallback, cutting the serialisation cost ~3x for a
        // dashboard that is often not even open.
        if (refreshed || menu.Revision != builtRevision || Time.unscaledTime >= nextRefresh)
        {
            nextRefresh = Time.unscaledTime + 1.5f;
            builtRevision = menu.Revision;
            try { stateJson = BuildState(); }
            catch (Exception exception)
            {
                log.Warning($"Dashboard state refresh failed: {exception.GetBaseException().Message}");
            }
        }
    }

    private void ServeLoop()
    {
        while (running)
        {
            HttpListenerContext? context = null;
            try { context = listener!.GetContext(); }
            catch { break; }
            try { Handle(context); }
            catch { try { context.Response.Close(); } catch { } }
        }
    }

    private void Handle(HttpListenerContext context)
    {
        var response = context.Response;
        response.KeepAlive = false;
        response.Headers["Cache-Control"] = "no-store";
        var path = context.Request.Url?.AbsolutePath ?? "/";
        switch (path)
        {
            case "/" or "/index.html":
                response.ContentType = "text/html; charset=utf-8";
                Write(response, Encoding.UTF8.GetBytes(indexHtml));
                break;
            case "/api/state":
                response.ContentType = StateMimeType;
                Write(response, Encoding.UTF8.GetBytes(stateJson));
                break;
            case "/api/activate":
                HandleActivate(context, response);
                break;
            case "/api/theme":
                HandleTheme(context, response);
                break;
            default:
                response.StatusCode = 404;
                Write(response, Encoding.UTF8.GetBytes("not found"));
                break;
        }
    }

    private void HandleActivate(HttpListenerContext context, HttpListenerResponse response)
    {
        var query = context.Request.QueryString;
        if (!int.TryParse(query["section"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var section)
            || !int.TryParse(query["row"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var row))
        {
            response.StatusCode = 400;
            response.ContentType = StateMimeType;
            Write(response, Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"bad index\"}"));
            return;
        }
        var search = query["search"];
        float? set = float.TryParse(query["set"], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
        if (string.IsNullOrEmpty(search)) search = null;
        commands.Enqueue((section, row, set, search));
        response.ContentType = StateMimeType;
        Write(response, Encoding.UTF8.GetBytes("{\"ok\":true}"));
    }

    private void HandleTheme(HttpListenerContext context, HttpListenerResponse response)
    {
        var set = context.Request.QueryString["set"];
        var cmd = set is "dark" or "light" ? set : "toggle";
        themeCommands.Enqueue(cmd);
        var next = cmd == "toggle"
            ? (menu.Settings.LightTheme.On ? "dark" : "light")
            : cmd;
        response.ContentType = StateMimeType;
        Write(response, Encoding.UTF8.GetBytes($"{{\"ok\":true,\"theme\":\"{next}\"}}"));
    }

    private static void Write(HttpListenerResponse response, byte[] body)
    {
        response.ContentLength64 = body.Length;
        response.OutputStream.Write(body, 0, body.Length);
        try { response.OutputStream.Close(); } catch { }
    }

    private string BuildState()
    {
        var builder = new StringBuilder(32768);
        builder.Append("{\"version\":\"").Append(Escape(Main.Version))
            .Append("\",\"theme\":\"").Append(menu.Settings.ThemeName)
            .Append("\",\"revision\":").Append(menu.Revision)
            .Append(",\"status\":\"").Append(Escape(menu.Status))
            .Append("\",\"runtime\":\"").Append(Escape(menu.RuntimeStatus))
            .Append("\",\"sections\":[");
        var sections = menu.Sections;
        for (var sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
        {
            var section = sections[sectionIndex];
            if (sectionIndex > 0) builder.Append(',');
            builder.Append("{\"title\":\"").Append(Escape(section.Title))
                .Append("\",\"description\":\"").Append(Escape(section.Description))
                .Append("\",\"rows\":[");
            for (var rowIndex = 0; rowIndex < section.Rows.Length; rowIndex++)
            {
                var row = section.Rows[rowIndex];
                if (rowIndex > 0) builder.Append(',');
                AppendRow(builder, row);
            }
            builder.Append("]}");
        }
        builder.Append("]}");
        return builder.ToString();
    }

    private void AppendRow(StringBuilder builder, HubMenu.HubRow row)
    {
        var kind = row.Setting is { Toggle: true } ? "toggle"
            : row.Setting != null ? "slider"
            : row.Search != null ? "search"
            : "action";
        var valueText = "";
        try { valueText = row.Value?.Invoke() ?? (row.Setting != null ? HubMenu.Format(row.Setting) : ""); }
        catch { valueText = ""; }
        var enabled = false;
        try { enabled = menu.Enabled(row); } catch { }

        builder.Append("{\"title\":\"").Append(Escape(row.Title))
            .Append("\",\"kind\":\"").Append(kind)
            .Append("\",\"value\":\"").Append(Escape(valueText))
            .Append("\",\"enabled\":").Append(enabled ? "true" : "false");
        if (row.Setting is { Toggle: true } toggle)
            builder.Append(",\"on\":").Append(toggle.On ? "true" : "false");
        else if (row.Setting is { } number)
            builder.Append(",\"num\":").Append(number.Value.ToString("0.####", CultureInfo.InvariantCulture))
                .Append(",\"min\":").Append(number.Minimum.ToString("0.####", CultureInfo.InvariantCulture))
                .Append(",\"max\":").Append(number.Maximum.ToString("0.####", CultureInfo.InvariantCulture))
                .Append(",\"step\":").Append(number.Step.ToString("0.####", CultureInfo.InvariantCulture));
        builder.Append('}');
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var builder = new StringBuilder(value.Length + 8);
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < ' ') builder.Append("\\u").Append(((int)character).ToString("x4"));
                    else builder.Append(character);
                    break;
            }
        }
        return builder.ToString();
    }

    private string LoadIndex()
    {
        using var stream = typeof(DashboardServer).Assembly.GetManifestResourceStream("Avelis.Dashboard.html");
        if (stream == null) throw new InvalidOperationException("Avelis.Dashboard.html resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private void Stop()
    {
        running = false;
        try { listener?.Stop(); } catch { }
        try { listener?.Close(); } catch { }
        listener = null;
        worker = null;
    }

    public void Dispose() => Stop();
}
