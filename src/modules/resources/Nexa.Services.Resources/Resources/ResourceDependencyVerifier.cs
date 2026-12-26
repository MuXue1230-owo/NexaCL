using Nexa.Services.Minecraft.Process;
namespace Nexa.Services.Resources;

public static class ResourceDependencyVerifier
{
    public static void Verify(LaunchModInventory added, LaunchModInventory existing)
    {
        if (!added.Complete || added.UnknownFiles > 0 || added.Mods.Any(m => !m.DependenciesComplete)) throw new InvalidDataException("下载文件的实际依赖表无法完整读取，未安装任何模组。");
        _ = VerifyForInstall(added, existing);
    }

    /// <summary>File integrity is checked by the caller. Incomplete loader metadata is advisory.</summary>
    public static string? VerifyForInstall(LaunchModInventory added, LaunchModInventory existing)
        => VerifyForInstall(added, existing, null, null);

    internal static InvalidDataException Conflict(string? id, string? current, string? currentVersion, string? incoming,
        string? incomingVersion, bool disabled = false, bool bothNew = false, bool sameName = false, bool bothLocal = false)
    {
        static string Label(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value) || value == "unknown") return fallback;
            int query = value.IndexOfAny(['?', '#']);
            if (query >= 0) value = value[..query];
            var name = value[(value.LastIndexOfAny(['/', '\\']) + 1)..];
            string clean = new(name.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c)
                is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator
                    or System.Globalization.UnicodeCategory.ParagraphSeparator)).Take(240).ToArray());
            return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
        }
        static string File(string? name, string? version) => $"{Label(name, "未命名文件")}（版本 {Label(version, "未知")}）";
        string title = sameName ? "文件名冲突" : disabled ? "已有禁用的模组" : "模组冲突";
        string advice = bothNew ? "请改选兼容版本，或取消冲突的可选依赖。" :
            disabled ? "请在版本管理的模组页启用兼容版本或移走旧版后重试。" :
            "请在版本管理的模组页检查现有文件，保留一个兼容版本后重试。";
        return new($"{title} · {Label(id, "模组标识未知")}\n" +
            $"{(bothNew ? "候选一" : "已有")} {File(current, currentVersion)}\n" +
            $"{(bothNew ? "候选二" : bothLocal ? "另一份" : "本次")} {File(incoming, incomingVersion)}\n{advice}未覆盖任何文件。");
    }

    internal static string? VerifyForInstall(LaunchModInventory added, LaunchModInventory existing,
        Func<LaunchModIdentity, bool, string?>? fileName, IReadOnlySet<string>? reused)
    {
        bool incomplete = !added.Complete || added.UnknownFiles > 0 || added.Mods.Any(m => !m.DependenciesComplete)
            || !existing.Complete || existing.UnknownFiles > 0;
        // An explicit install must not side-step a disabled copy by adding a differently
        // named file. The update verifier retains its own selection semantics.
        var existingIds = existing.Mods.Where(mod => !mod.NestedCandidate && (mod.Enabled || reused is not null))
            .OrderByDescending(mod => mod.Enabled).ToLookup(mod => mod.Id, StringComparer.Ordinal);
        var incoming = new Dictionary<string, LaunchModIdentity>(StringComparer.Ordinal);
        foreach (var candidate in added.Mods.Where(mod => !mod.NestedCandidate))
        {
            var previous = existingIds[candidate.Id].FirstOrDefault();
            bool bothNew = previous is null;
            if (previous is null && !incoming.TryGetValue(candidate.Id, out previous))
            { incoming.Add(candidate.Id, candidate); continue; }
            throw Conflict(candidate.Id, fileName?.Invoke(previous, bothNew), previous.Version,
                fileName?.Invoke(candidate, true), candidate.Version, disabled: !bothNew && !previous.Enabled, bothNew: bothNew);
        }
        var enabled = existing.Mods.Concat(added.Mods).Where(m => m.Enabled)
            .SelectMany(mod => mod.ProvidedIds.Prepend(KeyValuePair.Create(mod.Id, mod.Version)))
            .GroupBy(identity => identity.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(identity => identity.Value).ToArray(), StringComparer.Ordinal);
        List<string> missing = [];
        var checkedMods = added.Mods.Concat(existing.Mods.Where(mod => mod.Enabled && !mod.NestedCandidate
            && mod.ContentSha256 is { } hash && reused?.Contains(hash) == true));
        foreach (var mod in checkedMods)
            foreach (var dependency in mod.Dependencies)
            {
                // Runtime/loader requirements are checked by the existing launch preflight.
                if (dependency.Key is "minecraft" or "java" or "fabricloader" or "quilt_loader" or "forge" or "neoforge" or "cleanroom") continue;
                if (!enabled.TryGetValue(dependency.Key, out var candidates) || !candidates.Any(version => Satisfies(version, dependency.Value)))
                    missing.Add($"{mod.Id} 需要 {dependency.Key} {dependency.Value}");
            }
        if (missing.Count > 0 && existing.Complete && existing.UnknownFiles == 0)
            throw new InvalidDataException("实际依赖核验未通过。\n" + string.Join('\n', missing.Distinct().Take(20))
                + "\n请在版本管理的模组页检查依赖版本后重试。未覆盖任何文件。");
        return incomplete ? "部分模组的依赖元数据无法完整读取；文件校验已完成，请在启动游戏时确认兼容性。" : null;
    }

    public static string? VerifyUpdate(LaunchModInventory changed, LaunchModInventory retained, LaunchModInventory before)
    {
        string? notice = VerifyForInstall(changed, retained);
        var after = retained.Mods.Concat(changed.Mods).Where(mod => mod.Enabled)
            .SelectMany(mod => mod.ProvidedIds.Prepend(KeyValuePair.Create(mod.Id, mod.Version)))
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Value).ToArray(), StringComparer.Ordinal);
        var original = before.Mods.Where(mod => mod.Enabled)
            .SelectMany(mod => mod.ProvidedIds.Prepend(KeyValuePair.Create(mod.Id, mod.Version)))
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Value).ToArray(), StringComparer.Ordinal);
        foreach (var mod in retained.Mods.Where(mod => mod.Enabled))
            foreach (var dependency in mod.Dependencies)
                if (dependency.Key is not ("minecraft" or "java" or "fabricloader" or "quilt_loader" or "forge" or "neoforge" or "cleanroom")
                    && original.TryGetValue(dependency.Key, out var oldVersions) && oldVersions.Any(version => Satisfies(version, dependency.Value))
                    && (!after.TryGetValue(dependency.Key, out var versions) || !versions.Any(version => Satisfies(version, dependency.Value))))
                    throw new InvalidDataException($"更新会破坏已安装模组的依赖：{mod.Id} 需要 {dependency.Key} {dependency.Value}");
        return notice;
    }
    public static bool Satisfies(string actual, string range)
    {
        if (range is "*" or "") return true;
        if (actual == "unknown") return false;
        if (range.Contains("||", StringComparison.Ordinal)) return range.Split("||", StringSplitOptions.TrimEntries).Any(r => Satisfies(actual, r));
        if (range.StartsWith('[') || range.StartsWith('('))
        {
            int close = range.IndexOfAny([']', ')']);
            if (close < 0) return false;
            if (close < range.Length - 1) return Satisfies(actual, range[..(close + 1)]) || Satisfies(actual, range[(close + 1)..].TrimStart(','));
            var limits = range[1..^1].Split(',');
            if (limits.Length == 1) return Equal(actual, limits[0]);
            if (limits.Length != 2) return false;
            int? low = limits[0].Length == 0 ? null : Compare(actual, limits[0]);
            int? high = limits[1].Length == 0 ? null : Compare(actual, limits[1]);
            return (limits[0].Length == 0 || low is not null && (range[0] == '[' ? low >= 0 : low > 0))
                && (limits[1].Length == 0 || high is not null && (range[^1] == ']' ? high <= 0 : high < 0));
        }
        var terms = range.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length > 1) return terms.All(t => Satisfies(actual, t));
        string op = range.StartsWith(">=", StringComparison.Ordinal) || range.StartsWith("<=", StringComparison.Ordinal) ? range[..2]
            : range[0] is '>' or '<' or '=' or '^' or '~' ? range[..1] : "";
        string expected = range[op.Length..];
        if (expected.Contains('*') || expected.Contains('x'))
        {
            var pattern = expected.Split('.'); var parts = actual.Split('.');
            return pattern.Select((part, i) => part is "*" or "x" || i < parts.Length && parts[i] == part).All(v => v);
        }
        if (op.Length == 0 || op == "=") return Equal(actual, expected);
        int? comparison = Compare(actual, expected); if (comparison is null) return false;
        if (op is "^" or "~")
        {
            var parts = expected.Split('.').Select(p => int.TryParse(p, out int n) ? n : -1).ToArray();
            if (parts.Any(n => n < 0) || parts.Length > 4) return false;
            int bump = op == "~" ? Math.Min(1, parts.Length - 1) : Array.FindIndex(parts, p => p != 0);
            if (bump < 0) bump = parts.Length - 1;
            parts[bump]++; for (int i = bump + 1; i < parts.Length; i++) parts[i] = 0;
            return comparison >= 0 && Compare(actual, string.Join('.', parts)) < 0;
        }
        return op switch { ">=" => comparison >= 0, "<=" => comparison <= 0, ">" => comparison > 0, "<" => comparison < 0, _ => false };
    }
    private static bool Equal(string actual, string expected) => actual == expected || Compare(actual, expected) == 0;
    private static int? Compare(string actual, string expected)
    {
        var a = actual.Split('+')[0].Split('-', 2); var b = expected.Split('+')[0].Split('-', 2);
        var av = a[0].Split('.'); var bv = b[0].Split('.');
        for (int i = 0; i < Math.Max(av.Length, bv.Length); i++)
        {
            int x = 0, y = 0;
            if (i < av.Length && !int.TryParse(av[i], out x) || i < bv.Length && !int.TryParse(bv[i], out y)) return null;
            if (x != y) return x.CompareTo(y);
        }
        if (a.Length == 1 || b.Length == 1) return a.Length == b.Length ? 0 : a.Length == 1 ? 1 : -1;
        var ap = a[1].Split('.'); var bp = b[1].Split('.');
        for (int i = 0; i < Math.Min(ap.Length, bp.Length); i++)
        {
            bool an = long.TryParse(ap[i], out long x), bn = long.TryParse(bp[i], out long y);
            int comparison = an && bn ? x.CompareTo(y) : an != bn ? an ? -1 : 1 : string.Compare(ap[i], bp[i], StringComparison.Ordinal);
            if (comparison != 0) return comparison;
        }
        return ap.Length.CompareTo(bp.Length);
    }
}
