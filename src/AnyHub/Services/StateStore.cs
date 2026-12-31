using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using AnyHub.Models;

namespace AnyHub.Services;

public sealed class StateStore
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "AnyHub";

    private readonly string _filePath;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    public StateStore()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnyHub");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "state.json");
    }

    public PersistedState Load()
    {
        PersistedState state;
        try
        {
            if (File.Exists(_filePath))
            {
                string json = File.ReadAllText(_filePath);
                state = JsonSerializer.Deserialize<PersistedState>(json, _jsonOptions) ?? new PersistedState();
            }
            else
            {
                state = new PersistedState();
            }
        }
        catch { state = new PersistedState(); }

        state.Settings.AutoStart = IsAutoStartEnabled();
        return state;
    }

    public void Save(PersistedState state)
    {
        try
        {
            state.LastUpdatedUtc = DateTime.UtcNow;
            AtomicFile.Write(_filePath, JsonSerializer.Serialize(state, _jsonOptions));
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError(ex.ToString()); }
    }

    public bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(AppValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch { return false; }
    }

    public void SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return;
            if (enabled)
            {
                string exePath = Environment.ProcessPath ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(exePath))
                    key.SetValue(AppValueName, $"\"{exePath}\" --minimized");
            }
            else
            {
                key.DeleteValue(AppValueName, false);
            }
        }
        catch { }
    }
}

internal static class AtomicFile
{
    internal static void Write(string path, string contents)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, contents);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
