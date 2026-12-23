using System;
using System.Collections.Generic;

namespace BluePrinceFramework.Debug
{
    /// <summary>Descriptor for a single registered developer debug action.</summary>
    public sealed class DebugCommandEntry
    {
        public string Id { get; init; }
        public string Section { get; init; }
        public string Label { get; init; }
        public Func<string, string> Execute { get; init; }
        public Func<bool> IsActive { get; init; }
    }

    public interface IDebugCommandBuilder
    {
        void AddAction(string id, string label, Action action);
        void AddAction(string id, string label, Func<string, string> handler);
        void AddToggle(string id, string label, Func<bool> isActive, Action toggle);
    }

    /// <summary>
    /// Decoupled debug-command provider interface. Features or third-party mods register
    /// warps, state toggles, and verification commands without coupling a debug menu UI
    /// to concrete gameplay controllers.
    /// </summary>
    public interface IDebugCommandProvider
    {
        string SectionName { get; }
        int SortOrder => 0;
        void RegisterCommands(IDebugCommandBuilder builder);
    }

    /// <summary>
    /// Central registry for developer debug commands &amp; sections across all loaded mods.
    /// </summary>
    public static class DebugCommandRegistry
    {
        private sealed class SectionEntry
        {
            public string Name;
            public int SortOrder;
            public readonly List<DebugCommandEntry> Commands = new List<DebugCommandEntry>();
        }

        private sealed class BuilderImpl : IDebugCommandBuilder
        {
            private readonly SectionEntry _section;

            public BuilderImpl(SectionEntry section) => _section = section;

            public void AddAction(string id, string label, Action action)
            {
                AddAction(id, label, _ =>
                {
                    action?.Invoke();
                    return "OK";
                });
            }

            public void AddAction(string id, string label, Func<string, string> handler)
            {
                if (string.IsNullOrWhiteSpace(id) || handler == null) return;
                var entry = new DebugCommandEntry
                {
                    Id = id.Trim(),
                    Section = _section.Name,
                    Label = string.IsNullOrEmpty(label) ? id : label,
                    Execute = handler
                };
                _section.Commands.Add(entry);
                _byId[entry.Id] = entry;
            }

            public void AddToggle(string id, string label, Func<bool> isActive, Action toggle)
            {
                if (string.IsNullOrWhiteSpace(id) || toggle == null) return;
                var entry = new DebugCommandEntry
                {
                    Id = id.Trim(),
                    Section = _section.Name,
                    Label = string.IsNullOrEmpty(label) ? id : label,
                    IsActive = isActive,
                    Execute = _ =>
                    {
                        toggle();
                        return isActive != null ? (isActive() ? "ON" : "OFF") : "OK";
                    }
                };
                _section.Commands.Add(entry);
                _byId[entry.Id] = entry;
            }
        }

        private static readonly List<SectionEntry> _sections = new List<SectionEntry>(16);
        private static readonly Dictionary<string, DebugCommandEntry> _byId =
            new Dictionary<string, DebugCommandEntry>(StringComparer.OrdinalIgnoreCase);

        public static int CommandCount => _byId.Count;

        public static void RegisterProvider(IDebugCommandProvider provider)
        {
            if (provider == null) return;
            string secName = string.IsNullOrWhiteSpace(provider.SectionName) ? "General" : provider.SectionName;

            SectionEntry sec = null;
            for (int i = 0; i < _sections.Count; i++)
            {
                if (string.Equals(_sections[i].Name, secName, StringComparison.OrdinalIgnoreCase))
                {
                    sec = _sections[i];
                    break;
                }
            }
            if (sec == null)
            {
                sec = new SectionEntry { Name = secName, SortOrder = provider.SortOrder };
                _sections.Add(sec);
                _sections.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
            }

            try
            {
                provider.RegisterCommands(new BuilderImpl(sec));
            }
            catch (Exception ex)
            {
                FrameworkCore.LogError($"[DebugCommandRegistry] Provider '{secName}' failed RegisterCommands: {ex}");
            }
        }

        public static bool TryExecute(string commandId, string arg, out string result)
        {
            result = null;
            if (string.IsNullOrWhiteSpace(commandId)) return false;
            if (!_byId.TryGetValue(commandId.Trim(), out var entry)) return false;

            try
            {
                result = entry.Execute(arg) ?? "OK";
                return true;
            }
            catch (Exception ex)
            {
                result = $"ERR: {ex.Message}";
                FrameworkCore.LogError($"[DebugCommandRegistry] Command '{commandId}' threw: {ex}");
                return true;
            }
        }

        public static List<string> ListCommandIds()
        {
            var list = new List<string>(_byId.Count);
            foreach (var k in _byId.Keys) list.Add(k);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }
    }
}
