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
            foreach (var name in Enum.GetNames(type))
            {
                try
                {
                    var val = Convert.ChangeType(Enum.Parse(type, name), Enum.GetUnderlyingType(type), CultureInfo.InvariantCulture);
                    info.EnumMembers.Add($"{name} = {val}");
                }
                catch
                {
                    info.EnumMembers.Add(name);
                }
            }
            return info;
        }

        if (type.IsInterface) info.Kind = "interface";
        else if (typeof(Delegate).IsAssignableFrom(type)) info.Kind = "delegate";
        else if (type.IsValueType) info.Kind = "struct";
        else info.Kind = "class";

        if (type.IsAbstract && type.IsSealed) info.AccessModifiers += " static";
        else if (type.IsAbstract && !type.IsInterface) info.AccessModifiers += " abstract";
        else if (type.IsSealed && !type.IsValueType) info.AccessModifiers += " sealed";

        BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        Type? baseType = type.BaseType != null && type.BaseType != typeof(object) && type.BaseType != typeof(ValueType) ? type.BaseType : null;
        Type[] interfaces = type.GetInterfaces();

        FieldInfo[] rawFields = type.GetFields(flags);
        var fields = new List<FieldInfo>(rawFields.Length);
        int omittedHere = 0;
        for (int i = 0; i < rawFields.Length; i++)
        {
            var f = rawFields[i];
            if (f.IsSpecialName) continue;
            if (_stripInterop && IsInteropPlumbingField(f))
            {
                omittedHere++;
                continue;
            }
            fields.Add(f);
        }

        PropertyInfo[] properties = type.GetProperties(flags);
        EventInfo[] events = type.GetEvents(flags);

        ConstructorInfo[] rawConstructors = type.GetConstructors(flags);
        var constructors = new List<ConstructorInfo>(rawConstructors.Length);
        for (int i = 0; i < rawConstructors.Length; i++)
        {
            var c = rawConstructors[i];
            if (_stripInterop && IsInteropPlumbingConstructor(c))
            {
                omittedHere++;
                continue;
            }
            constructors.Add(c);
        }

        if (omittedHere > 0) Interlocked.Add(ref _omittedInteropMembers, omittedHere);

        MethodInfo[] rawMethods = type.GetMethods(flags);
        var methods = new List<MethodInfo>(rawMethods.Length);
        for (int i = 0; i < rawMethods.Length; i++)
        {
            var m = rawMethods[i];
            if (!m.IsSpecialName) methods.Add(m);
        }

        // 파일에 실제로 등장하는 타입만으로 using을 만들고, 이름이 겹치는 타입은 네임스페이스를 붙인다.
        // (예: Il2CppSystem.Collections.Generic.List 를 System List 로 오인하지 않도록)
        var referenced = new List<Type?>(1 + interfaces.Length + fields.Count + properties.Length + events.Length + constructors.Count * 2 + methods.Count * 2)
        {
            baseType
        };
        for (int i = 0; i < interfaces.Length; i++) referenced.Add(interfaces[i]);
        for (int i = 0; i < fields.Count; i++) referenced.Add(fields[i].FieldType);
        for (int i = 0; i < properties.Length; i++) referenced.Add(properties[i].PropertyType);
        for (int i = 0; i < events.Length; i++) referenced.Add(events[i].EventHandlerType);
        for (int i = 0; i < constructors.Count; i++)
        {
            var ps = constructors[i].GetParameters();
            for (int j = 0; j < ps.Length; j++) referenced.Add(ps[j].ParameterType);
        }
        for (int i = 0; i < methods.Count; i++)
        {
            var m = methods[i];
            referenced.Add(m.ReturnType);
            var ps = m.GetParameters();
            for (int j = 0; j < ps.Length; j++) referenced.Add(ps[j].ParameterType);
        }

        var names = new TypeNameFormatter(info.Namespace, referenced, GetNamespaceIndex);
        info.Usings = names.Usings;

        if (baseType != null)
        {
            info.BaseType = names.Format(baseType);
        }

        foreach (var iface in interfaces)
        {
            info.Interfaces.Add(names.Format(iface));
        }

        foreach (var field in fields)
        {
            string val = "";
            if (field.IsLiteral && !field.IsInitOnly)
            {
                try { val = $" = {FormatLiteral(field.GetRawConstantValue())}"; } catch { }
            }
            info.Fields.Add($"{GetFieldModifiers(field)} {names.Format(field.FieldType)} {field.Name}{val};");
        }

        foreach (var prop in properties)
        {
            var getMethod = prop.GetGetMethod(true);
            var setMethod = prop.GetSetMethod(true);

            string getStr = getMethod != null ? (getMethod.IsPublic ? "get; " : $"{GetMethodAccess(getMethod)} get; ") : "";
            string setStr = setMethod != null ? (setMethod.IsPublic ? "set; " : $"{GetMethodAccess(setMethod)} set; ") : "";
            string access = getMethod != null ? GetMethodAccess(getMethod) : (setMethod != null ? GetMethodAccess(setMethod) : "public");
            var accessor = getMethod ?? setMethod;
            string mods = accessor != null ? GetMethodModifiers(accessor) : "";

            info.Properties.Add($"{access}{mods} {names.Format(prop.PropertyType)} {prop.Name} {{ {getStr}{setStr}}}");
        }

        foreach (var ev in events)
        {
            info.Events.Add($"public event {names.Format(ev.EventHandlerType)} {ev.Name};");
        }

        string ctorName = StripArity(type.Name);
        foreach (var ctor in constructors)
        {
            string access = ctor.IsStatic ? "static" : GetMethodAccess(ctor);
            string paramsStr = string.Join(", ", ctor.GetParameters().Select(p => FormatParameter(p, names)));
            info.Constructors.Add($"{access} {ctorName}({paramsStr});");
        }

        foreach (var method in methods)
        {
            string retType = (method.ReturnType.IsByRef ? "ref " : "") + names.Format(method.ReturnType);
            string paramsStr = string.Join(", ", method.GetParameters().Select(p => FormatParameter(p, names)));
            string genArgs = method.IsGenericMethod ? $"<{string.Join(", ", method.GetGenericArguments().Select(t => t.Name))}>" : "";
            string methodConstraints = method.IsGenericMethodDefinition
                ? FormatConstraintsString(method.GetGenericArguments(), names)
                : "";

            info.Methods.Add($"{GetMethodAccess(method)}{GetMethodModifiers(method)} {retType} {method.Name}{genArgs}({paramsStr}){methodConstraints};");
        }

        if (type.IsGenericTypeDefinition)
        {
            int inherited = type.DeclaringType?.GetGenericArguments().Length ?? 0;
            var ownGenerics = type.GetGenericArguments().Skip(inherited).ToArray();
            info.GenericConstraints = FormatConstraintsList(ownGenerics, names);
        }

        return info;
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
