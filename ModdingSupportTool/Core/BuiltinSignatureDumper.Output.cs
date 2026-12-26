#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace ModdingSupportTool.Core;

public sealed partial class BuiltinSignatureDumper
{
    private sealed class TypeNameFormatter
    {
        private readonly HashSet<string> _ambiguousNames = new HashSet<string>(StringComparer.Ordinal);

        public List<string> Usings { get; }

        public TypeNameFormatter(string currentNamespace, IEnumerable<Type?> referencedTypes, Func<Assembly, Dictionary<string, HashSet<string>>> getNamespaceIndex)
        {
            var namedTypes = new List<Type>();
            foreach (var t in referencedTypes) CollectNamedTypes(t, namedTypes);

            var usings = new HashSet<string>(StringComparer.Ordinal);
            var assemblies = new HashSet<Assembly>();
            foreach (var t in namedTypes)
            {
                string ns = GetNamespace(t);
                if (ns.Length > 0 && ns != currentNamespace) usings.Add(ns);
                assemblies.Add(t.Assembly);
            }
            Usings = usings.OrderBy(n => n, StringComparer.Ordinal).ToList();

            // 현재 네임스페이스·using 네임스페이스·전역 중 두 곳 이상에 같은 이름의 타입이 있으면 모호하다.
            var visible = new HashSet<string>(usings, StringComparer.Ordinal) { currentNamespace, string.Empty };
            var indexes = assemblies.Select(getNamespaceIndex).ToList();
            foreach (var t in namedTypes)
            {
                string name = GetOutermostType(t).Name;
                if (_ambiguousNames.Contains(name)) continue;
                int owners = visible.Count(ns => indexes.Any(index => index.TryGetValue(ns, out var typeNames) && typeNames.Contains(name)));
                if (owners > 1) _ambiguousNames.Add(name);
            }
        }

        public string Format(Type? t)
        {
            if (t == null) return "void";
            if (t.IsByRef) return Format(t.GetElementType());
            if (t.IsPointer) return Format(t.GetElementType()) + "*";
            if (t.IsArray) return Format(t.GetElementType()) + "[" + new string(',', t.GetArrayRank() - 1) + "]";
            if (t.IsGenericParameter) return t.Name;
            if (TypeKeywords.TryGetValue(t, out var keyword)) return keyword;

            string name = GetNestedName(t);
            if (_ambiguousNames.Contains(GetOutermostType(t).Name))
            {
                string ns = GetNamespace(t);
                name = ns.Length > 0 ? $"{ns}.{name}" : $"global::{name}";
            }

            if (t.IsGenericType)
            {
                name += $"<{string.Join(", ", t.GetGenericArguments().Select(Format))}>";
            }

            return name;
        }

        private static void CollectNamedTypes(Type? t, List<Type> output)
        {
            if (t == null || t.IsGenericParameter) return;
            if (t.HasElementType)
            {
                CollectNamedTypes(t.GetElementType(), output);
                return;
            }
            if (t.IsGenericType)
            {
                foreach (var arg in t.GetGenericArguments()) CollectNamedTypes(arg, output);
            }
            if (!TypeKeywords.ContainsKey(t)) output.Add(t);
        }
    }

    private static int WriteIndividualFiles(string decompileDir, List<TypeSignatureInfo> infos, ParallelOptions parallel, Action<string, string>? fileWritten)
    {
        // 경로 결정은 순서에 의존하므로(대소문자만 다른 이름엔 _2 접미사) 순차로 하고, 실제 쓰기만 병렬로 한다.
        // Windows 파일 시스템은 대소문자를 구분하지 않으므로, 같은 경로가 또 나오면 번호를 붙여 덮어쓰기를 막는다.
        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filePaths = new string[infos.Count];

        for (int i = 0; i < infos.Count; i++)
        {
            var info = infos[i];
            string nsPath = info.Namespace.Length == 0
                ? "Global"
                : string.Join(Path.DirectorySeparatorChar.ToString(), info.Namespace.Split('.').Select(SanitizeFileName));
            string targetDir = Path.Combine(decompileDir, nsPath);

            string safeFileName = SanitizeFileName(info.FileStem);
            string filePath = Path.Combine(targetDir, safeFileName + ".cs");
            for (int suffix = 2; !usedPaths.Add(filePath); suffix++)
            {
                filePath = Path.Combine(targetDir, $"{safeFileName}_{suffix}.cs");
            }
            filePaths[i] = filePath;
        }

        foreach (var dir in filePaths.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(dir!);
        }

        Parallel.For(0, infos.Count, parallel, i =>
        {
            string content = RenderType(infos[i]);
            File.WriteAllText(filePaths[i], content, Utf8NoBom);
            fileWritten?.Invoke(filePaths[i], content);
        });
        return infos.Count;
    }

    private static string RenderType(TypeSignatureInfo info)
    {
        var sb = new StringBuilder(1024);
        foreach (var ns in info.Usings) sb.Append("using ").Append(ns).AppendLine(";");
        if (info.Usings.Count > 0) sb.AppendLine();

        // 전역 타입은 namespace 블록 없이 쓴다. (가짜 "Global" 네임스페이스를 쓰면 모드 코드에서 using 오류가 난다)
        bool hasNamespace = info.Namespace.Length > 0;
        string indent = hasNamespace ? "    " : "";
        if (hasNamespace)
        {
            sb.Append("namespace ").AppendLine(info.Namespace);
            sb.AppendLine("{");
        }

        var bases = new List<string>();
        if (!string.IsNullOrEmpty(info.BaseType)) bases.Add(info.BaseType!);
        bases.AddRange(info.Interfaces);
        string baseClause = bases.Count > 0 ? $" : {string.Join(", ", bases)}" : "";

        if (info.DeclaringTypeName != null) sb.Append(indent).Append("// Nested in: ").AppendLine(info.DeclaringTypeName);
        string typeConstraints = info.GenericConstraints.Count > 0 ? " " + string.Join(" ", info.GenericConstraints) : "";
        sb.Append(indent).Append(info.AccessModifiers).Append(' ').Append(info.Kind).Append(' ').Append(info.Name).Append(baseClause).AppendLine(typeConstraints);
        sb.Append(indent).AppendLine("{");

        string memberIndent = indent + "    ";
        if (info.Kind == "enum")
        {
            foreach (var member in info.EnumMembers) sb.Append(memberIndent).Append(member).AppendLine(",");
        }
        else
        {
            AppendSection(sb, memberIndent, "Fields", info.Fields);
            AppendSection(sb, memberIndent, "Properties", info.Properties);
            AppendSection(sb, memberIndent, "Events", info.Events);
            AppendSection(sb, memberIndent, "Constructors", info.Constructors);
            AppendSection(sb, memberIndent, "Methods", info.Methods);
        }

        sb.Append(indent).AppendLine("}");
        if (hasNamespace) sb.AppendLine("}");
        return sb.ToString();
    }

    private static void AppendSection(StringBuilder sb, string indent, string title, List<string> lines)
    {
        if (lines.Count == 0) return;
        if (sb[sb.Length - 1 - Environment.NewLine.Length] != '{') sb.AppendLine();
        sb.Append(indent).Append("// ").AppendLine(title);
        foreach (var line in lines) sb.Append(indent).AppendLine(line);
    }

    private static string SanitizeFileName(string fileName)
    {
        var sb = new StringBuilder(fileName.Length);
        foreach (char c in fileName)
        {
            sb.Append(InvalidFileNameChars.Contains(c) ? '_' : c);
        }
        string cleaned = sb.ToString().TrimEnd('.', ' ');
        if (cleaned.Length == 0 || cleaned == "." || cleaned == "..") return "Type";
        int dot = cleaned.IndexOf('.');
        string stem = (dot >= 0 ? cleaned.Substring(0, dot) : cleaned).TrimEnd('.', ' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            (stem.Length == 4 &&
             (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
              stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
             stem[3] >= '1' && stem[3] <= '9'))
        {
            return "_" + cleaned;
        }
        return cleaned;
    }
}
