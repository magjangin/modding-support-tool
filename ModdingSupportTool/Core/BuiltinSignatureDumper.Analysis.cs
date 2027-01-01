#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

namespace ModdingSupportTool.Core;

public sealed partial class BuiltinSignatureDumper
{
    private TypeSignatureInfo AnalyzeType(Type type)
    {
        var info = new TypeSignatureInfo
        {
            Namespace = GetNamespace(type),
            Name = GetDeclarationName(type),
            FileStem = GetFileStem(type),
            DeclaringTypeName = type.DeclaringType != null ? GetNestedName(type.DeclaringType) : null,
            AccessModifiers = GetTypeAccess(type)
        };

        if (type.IsEnum)
        {
            info.Kind = "enum";
            info.EnumMembers.AddRange(DescribeEnumMembers(type));
            return info;
        }

        info.Kind = GetTypeKind(type);
        if (type.IsAbstract && type.IsSealed) info.AccessModifiers += " static";
        else if (type.IsAbstract && !type.IsInterface) info.AccessModifiers += " abstract";
        else if (type.IsSealed && !type.IsValueType) info.AccessModifiers += " sealed";

        var members = CollectMembers(type);

        // 파일에 실제로 등장하는 타입만으로 using을 만들고, 이름이 겹치는 타입은 네임스페이스를 붙인다.
        // (예: Il2CppSystem.Collections.Generic.List 를 System List 로 오인하지 않도록)
        var names = new TypeNameFormatter(info.Namespace, members.ReferencedTypes(), GetNamespaceIndex);
        info.Usings = names.Usings;

        if (members.BaseType != null) info.BaseType = names.Format(members.BaseType);
        foreach (var iface in members.Interfaces) info.Interfaces.Add(names.Format(iface));
        foreach (var field in members.Fields) info.Fields.Add(DescribeField(field, names));
        foreach (var prop in members.Properties) info.Properties.Add(DescribeProperty(prop, names));
        foreach (var ev in members.Events) info.Events.Add(DescribeEvent(ev, names));

        string ctorName = StripArity(type.Name);
        foreach (var ctor in members.Constructors)
        {
            string access = ctor.IsStatic ? "static" : GetMethodAccess(ctor);
            string paramsStr = string.Join(", ", ctor.GetParameters().Select(p => FormatParameter(p, names)));
            info.Constructors.Add($"{access} {ctorName}({paramsStr});");
        }

        foreach (var method in members.Methods) info.Methods.Add(DescribeMethod(method, names));

        if (type.IsGenericTypeDefinition)
        {
            int inherited = type.DeclaringType?.GetGenericArguments().Length ?? 0;
            var ownGenerics = type.GetGenericArguments().Skip(inherited).ToArray();
            info.GenericConstraints = FormatConstraintsList(ownGenerics, names);
        }

        return info;
    }

    /// <summary>한 타입에서 레퍼런스에 적을 멤버들.</summary>
    private sealed record TypeMembers(
        Type? BaseType,
        Type[] Interfaces,
        List<FieldInfo> Fields,
        PropertyInfo[] Properties,
        EventInfo[] Events,
        List<ConstructorInfo> Constructors,
        List<MethodInfo> Methods)
    {
        public List<Type?> ReferencedTypes()
        {
            var referenced = new List<Type?>(1 + Interfaces.Length + Fields.Count + Properties.Length + Events.Length + Constructors.Count * 2 + Methods.Count * 2)
            {
                BaseType
            };
            referenced.AddRange(Interfaces);
            foreach (var f in Fields) referenced.Add(f.FieldType);
            foreach (var p in Properties) referenced.Add(p.PropertyType);
            foreach (var e in Events) referenced.Add(e.EventHandlerType);
            foreach (var c in Constructors)
            {
                foreach (var p in c.GetParameters()) referenced.Add(p.ParameterType);
            }
            foreach (var m in Methods)
            {
                referenced.Add(m.ReturnType);
                foreach (var p in m.GetParameters()) referenced.Add(p.ParameterType);
            }
            return referenced;
        }
    }

    /// <summary>선언된 멤버를 모은다. 인터롭 배관(네이티브 포인터 필드 등)을 빼기로 했으면 빼고 그 수를 센다.</summary>
    private TypeMembers CollectMembers(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        Type? baseType = type.BaseType != null && type.BaseType != typeof(object) && type.BaseType != typeof(ValueType) ? type.BaseType : null;
        int omittedHere = 0;

        var fields = new List<FieldInfo>();
        foreach (var f in type.GetFields(flags))
        {
            if (f.IsSpecialName) continue;
            if (_stripInterop && IsInteropPlumbingField(f)) omittedHere++;
            else fields.Add(f);
        }

        var constructors = new List<ConstructorInfo>();
        foreach (var c in type.GetConstructors(flags))
        {
            if (_stripInterop && IsInteropPlumbingConstructor(c)) omittedHere++;
            else constructors.Add(c);
        }

        if (omittedHere > 0) Interlocked.Add(ref _omittedInteropMembers, omittedHere);

        var methods = new List<MethodInfo>();
        foreach (var m in type.GetMethods(flags))
        {
            if (!m.IsSpecialName) methods.Add(m);
        }

        return new TypeMembers(baseType, type.GetInterfaces(), fields, type.GetProperties(flags), type.GetEvents(flags), constructors, methods);
    }

    private static string GetTypeKind(Type type)
    {
        if (type.IsInterface) return "interface";
        if (typeof(Delegate).IsAssignableFrom(type)) return "delegate";
        return type.IsValueType ? "struct" : "class";
    }

    private static IEnumerable<string> DescribeEnumMembers(Type type)
    {
        foreach (var name in Enum.GetNames(type))
        {
            string text = name;
            try
            {
                var val = Convert.ChangeType(Enum.Parse(type, name), Enum.GetUnderlyingType(type), CultureInfo.InvariantCulture);
                text = $"{name} = {val}";
            }
            catch
            {
                // 값을 못 읽으면 이름만 적는다
            }
            yield return text;
        }
    }

    private static string DescribeField(FieldInfo field, TypeNameFormatter names)
    {
        string val = "";
        if (field.IsLiteral && !field.IsInitOnly)
        {
            try { val = $" = {FormatLiteral(field.GetRawConstantValue())}"; } catch { }
        }
        return $"{GetFieldModifiers(field)} {names.Format(field.FieldType)} {field.Name}{val};";
    }

    private static string DescribeProperty(PropertyInfo prop, TypeNameFormatter names)
    {
        var getMethod = prop.GetGetMethod(true);
        var setMethod = prop.GetSetMethod(true);
        var accessor = getMethod ?? setMethod;

        string access = accessor != null ? GetMethodAccess(accessor) : "public";
        string mods = accessor != null ? GetMethodModifiers(accessor) : "";
        return $"{access}{mods} {names.Format(prop.PropertyType)} {prop.Name} {{ {DescribeAccessor(getMethod, "get")}{DescribeAccessor(setMethod, "set")}}}";
    }

    private static string DescribeAccessor(MethodInfo? accessor, string keyword)
    {
        if (accessor == null) return "";
        return accessor.IsPublic ? keyword + "; " : $"{GetMethodAccess(accessor)} {keyword}; ";
    }

    // 전에는 private·static 이벤트도 모두 public event 로 적어, 패치 코드가 직접 접근하려다 컴파일되지 않았다.
    private static string DescribeEvent(EventInfo ev, TypeNameFormatter names)
    {
        var accessor = ev.GetAddMethod(true) ?? ev.GetRemoveMethod(true);
        string access = accessor != null ? GetMethodAccess(accessor) : "public";
        string mods = accessor != null ? GetMethodModifiers(accessor) : "";
        return $"{access}{mods} event {names.Format(ev.EventHandlerType)} {ev.Name};";
    }

    private static string DescribeMethod(MethodInfo method, TypeNameFormatter names)
    {
        string retType = (method.ReturnType.IsByRef ? "ref " : "") + names.Format(method.ReturnType);
        string paramsStr = string.Join(", ", method.GetParameters().Select(p => FormatParameter(p, names)));
        string genArgs = method.IsGenericMethod ? $"<{string.Join(", ", method.GetGenericArguments().Select(t => t.Name))}>" : "";
        string constraints = method.IsGenericMethodDefinition ? FormatConstraintsString(method.GetGenericArguments(), names) : "";
        return $"{GetMethodAccess(method)}{GetMethodModifiers(method)} {retType} {method.Name}{genArgs}({paramsStr}){constraints};";
    }

    private static string FormatConstraintsString(Type[] genericParams, TypeNameFormatter names)
    {
        var list = FormatConstraintsList(genericParams, names);
        return list.Count > 0 ? " " + string.Join(" ", list) : "";
    }

    private static List<string> FormatConstraintsList(Type[] genericParams, TypeNameFormatter names)
    {
        var result = new List<string>();
        foreach (var p in genericParams)
        {
            if (!p.IsGenericParameter) continue;
            var clauses = new List<string>();
            var attrs = p.GenericParameterAttributes;
            var special = attrs & GenericParameterAttributes.SpecialConstraintMask;

            if ((special & GenericParameterAttributes.ReferenceTypeConstraint) != 0) clauses.Add("class");
            if ((special & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0) clauses.Add("struct");

            foreach (var constraint in p.GetGenericParameterConstraints())
            {
                if (constraint == typeof(ValueType)) continue;
                clauses.Add(names.Format(constraint));
            }

            if ((special & GenericParameterAttributes.DefaultConstructorConstraint) != 0 &&
                (special & GenericParameterAttributes.NotNullableValueTypeConstraint) == 0)
            {
                clauses.Add("new()");
            }

            if (clauses.Count > 0)
            {
                result.Add($"where {p.Name} : {string.Join(", ", clauses)}");
            }
        }
        return result;
    }

    private static string GetTypeAccess(Type type)
    {
        if (type.IsPublic || type.IsNestedPublic) return "public";
        if (type.IsNestedPrivate) return "private";
        if (type.IsNestedFamily) return "protected";
        if (type.IsNestedAssembly || type.IsNotPublic) return "internal";
        if (type.IsNestedFamORAssem) return "protected internal";
        if (type.IsNestedFamANDAssem) return "private protected";
        return "internal";
    }

    private static string FormatParameter(ParameterInfo p, TypeNameFormatter names)
    {
        string prefix = "";
        if (p.IsOut) prefix = "out ";
        else if (p.ParameterType.IsByRef) prefix = "ref ";
        else if (p.GetCustomAttributes(typeof(ParamArrayAttribute), false).Any()) prefix = "params ";

        string def = p.HasDefaultValue ? $" = {FormatLiteral(p.DefaultValue)}" : "";
        return $"{prefix}{names.Format(p.ParameterType)} {p.Name}{def}";
    }

    // 상수/기본값을 C# 리터럴 형태로 표기한다. (문자열 따옴표·이스케이프, true/false, 문화권과 무관한 숫자)
    private static string FormatLiteral(object? value)
    {
        switch (value)
        {
            case null: return "null";
            case string s: return "\"" + EscapeLiteral(s, '"') + "\"";
            case char c: return "'" + EscapeLiteral(c.ToString(), '\'') + "'";
            case bool b: return b ? "true" : "false";
            // float/decimal은 접미사가 없으면 C# 상수로 컴파일되지 않는다. "R"은 런타임과 무관하게 값을 정확히 되살리는 표기다.
            case float f:
                if (float.IsNaN(f)) return "float.NaN";
                if (float.IsInfinity(f)) return f > 0 ? "float.PositiveInfinity" : "float.NegativeInfinity";
                return f.ToString("R", CultureInfo.InvariantCulture) + "F";
            case double d:
                if (double.IsNaN(d)) return "double.NaN";
                if (double.IsInfinity(d)) return d > 0 ? "double.PositiveInfinity" : "double.NegativeInfinity";
                return d.ToString("R", CultureInfo.InvariantCulture);
            case decimal m: return m.ToString(CultureInfo.InvariantCulture) + "M";
            case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
            default: return value.ToString() ?? string.Empty;
        }
    }

    private static string EscapeLiteral(string text, char quote)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '\0': sb.Append(@"\0"); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\t': sb.Append(@"\t"); break;
                default:
                    if (c == quote) sb.Append('\\').Append(c);
                    else if (char.IsControl(c)) sb.Append($"\\u{(int)c:X4}");
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    private static string GetFieldModifiers(FieldInfo f)
    {
        string access = f.IsPublic ? "public"
            : f.IsPrivate ? "private"
            : f.IsFamily ? "protected"
            : f.IsFamilyOrAssembly ? "protected internal"
            : f.IsFamilyAndAssembly ? "private protected"
            : "internal";
        if (f.IsLiteral) return $"{access} const";
        if (f.IsStatic && f.IsInitOnly) return $"{access} static readonly";
        if (f.IsStatic) return $"{access} static";
        if (f.IsInitOnly) return $"{access} readonly";
        return access;
    }

    private static string GetMethodAccess(MethodBase m)
    {
        if (m.IsPublic) return "public";
        if (m.IsPrivate) return "private";
        if (m.IsFamily) return "protected";
        if (m.IsAssembly) return "internal";
        if (m.IsFamilyOrAssembly) return "protected internal";
        return "internal";
    }

    private static string GetMethodModifiers(MethodBase m)
    {
        var parts = new List<string>();
        if (m.IsStatic) parts.Add("static");

        // C# 컴파일러는 virtual 선언에는 NewSlot을 붙이고 override에는 붙이지 않는다.
        bool isOverride = m.IsVirtual && (m.Attributes & MethodAttributes.NewSlot) == 0 && OverridesBaseMethod(m);
        if (m.IsAbstract) parts.Add(isOverride ? "abstract override" : "abstract");
        else if (isOverride) parts.Add(m.IsFinal ? "sealed override" : "override");
        else if (m.IsVirtual && !m.IsFinal) parts.Add("virtual");
        return parts.Count > 0 ? " " + string.Join(" ", parts) : "";
    }

    private static bool OverridesBaseMethod(MethodBase m)
    {
        if (!(m is MethodInfo mi)) return false;
        try
        {
            return mi.GetBaseDefinition().DeclaringType != mi.DeclaringType;
        }
        catch
        {
            // 베이스 타입을 읽지 못하면 NewSlot 플래그만으로 판단한다.
            return true;
        }
    }

    private Dictionary<string, HashSet<string>> GetNamespaceIndex(Assembly asm) => _namespaceIndex.GetOrAdd(asm, BuildNamespaceIndex);

    private Dictionary<string, HashSet<string>> BuildNamespaceIndex(Assembly asm)
    {
        var index = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        Type?[] types;
        try { types = asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types; }
        catch { types = Array.Empty<Type>(); }

        foreach (var t in types)
        {
            // 다른 어셈블리의 non-public 타입은 이름 충돌을 일으키지 않는다.
            if (t == null || t.IsNested || (!t.IsPublic && asm != _targetAssembly)) continue;
            string ns = t.Namespace ?? string.Empty;
            if (!index.TryGetValue(ns, out var typeNames))
            {
                typeNames = new HashSet<string>(StringComparer.Ordinal);
                index[ns] = typeNames;
            }
            typeNames.Add(t.Name);
        }
        return index;
    }

    private static Type GetOutermostType(Type t)
    {
        while (t.DeclaringType != null) t = t.DeclaringType;
        return t;
    }

    private static string GetNamespace(Type t) => GetOutermostType(t).Namespace ?? string.Empty;

    private static string StripArity(string name)
    {
        int tick = name.IndexOf('`');
        return tick >= 0 ? name.Substring(0, tick) : name;
    }

    // 다른 타입에서 참조할 때 쓰는 이름 (예: ScreenEffectCollection.FlashType)
    private static string GetNestedName(Type t) =>
        t.DeclaringType == null ? StripArity(t.Name) : GetNestedName(t.DeclaringType) + "." + StripArity(t.Name);

    // 파일 이름: 중첩 타입은 바깥 타입 이름을 앞에 붙여 같은 이름끼리 덮어쓰지 않게 한다.
    private static string GetFileStem(Type t) =>
        t.DeclaringType == null ? t.Name : GetFileStem(t.DeclaringType) + "." + t.Name;

    // 선언부 이름: 자기 자신이 선언한 제네릭 파라미터만 붙인다.
    private static string GetDeclarationName(Type t)
    {
        string name = StripArity(t.Name);
        int inherited = t.DeclaringType?.GetGenericArguments().Length ?? 0;
        var own = t.GetGenericArguments().Skip(inherited).Select(a => a.Name).ToArray();
        return own.Length > 0 ? $"{name}<{string.Join(", ", own)}>" : name;
    }
}
