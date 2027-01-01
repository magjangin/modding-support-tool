using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;

namespace ModdingSupportTool.Core.Reference;

public sealed partial class ClosureInspector
{
    // ───────────────────────────── 주소 색인 (ICF) ─────────────────────────────

    // 모든 어셈블리의 메서드를 RVA로 묶는다. ICF는 GameAssembly.dll 전체에서 일어나므로 UnityEngine·mscorlib 메서드와도 겹친다.
    // MetadataLoadContext로 메서드마다 속성을 읽으면 큰 게임에서 15초가 넘게 걸려서, 메타데이터 테이블을 직접 병렬로 읽는다.
    private Dictionary<string, List<AddressEntry>> GetAddressMap(CancellationToken ct)
    {
        if (_addressMap != null) return _addressMap;

        // 먼저 끝난 순서로 모으면 같은 질문의 답이 실행마다 달라진다. 게임 코드를 앞에 두고 순서를 고정한다.
        var paths = _assemblyPaths.Where(File.Exists)
            .OrderBy(path => Path.GetFileName(path).StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var perAssembly = new List<(string Rva, AddressEntry Entry)>[paths.Length];
        Parallel.For(0, paths.Length, new ParallelOptions { CancellationToken = ct }, i => perAssembly[i] = AddressIndexer.Index(paths[i]));

        var map = new Dictionary<string, List<AddressEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rva, entry) in perAssembly.SelectMany(x => x))
        {
            if (!map.TryGetValue(rva, out var list)) map[rva] = list = new List<AddressEntry>();
            list.Add(entry);
        }
        return _addressMap = map;
    }

    private sealed record AddressEntry(string Assembly, int Token, string Display);

    private static class AddressIndexer
    {
        public static List<(string, AddressEntry)> Index(string path)
        {
            var result = new List<(string, AddressEntry)>();
            try
            {
                using var stream = File.OpenRead(path);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata) return result;
                var md = pe.GetMetadataReader();
                if (!md.IsAssembly) return result;
                string asmName = md.GetString(md.GetAssemblyDefinition().Name);
                var isAddressCtor = new Dictionary<EntityHandle, bool>();
                var provider = new StringTypeProvider();

                foreach (var typeHandle in md.TypeDefinitions)
                {
                    var typeDef = md.GetTypeDefinition(typeHandle);
                    string? typeName = null;
                    foreach (var methodHandle in typeDef.GetMethods())
                    {
                        var methodDef = md.GetMethodDefinition(methodHandle);
                        foreach (var attrHandle in methodDef.GetCustomAttributes())
                        {
                            var attr = md.GetCustomAttribute(attrHandle);
                            if (!isAddressCtor.TryGetValue(attr.Constructor, out bool isAddress))
                            {
                                isAddressCtor[attr.Constructor] = isAddress = IsAddressAttribute(md, attr.Constructor);
                            }
                            if (!isAddress) continue;

                            string? rva = null;
                            try
                            {
                                var value = attr.DecodeValue(provider);
                                foreach (var arg in value.NamedArguments)
                                {
                                    if (arg.Name == "RVA") rva = arg.Value?.ToString();
                                }
                            }
                            catch (Exception) { /* 형식이 다른 속성은 건너뛴다 */ }

                            if (string.IsNullOrEmpty(rva) || rva == "-1" || rva == "0x0") break;
                            typeName ??= TypeDisplay(md, typeHandle);
                            string name = md.GetString(methodDef.Name);
                            result.Add((rva, new AddressEntry(asmName, MetadataTokens.GetToken(methodHandle), $"{typeName}.{name}")));
                            break;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 메타데이터가 깨진 DLL은 공유 주소 집계에서 뺀다.
            }
            return result;
        }

        private static bool IsAddressAttribute(MetadataReader md, EntityHandle ctor)
        {
            StringHandle name, ns;
            switch (ctor.Kind)
            {
                case HandleKind.MethodDefinition:
                    var declaring = md.GetTypeDefinition(md.GetMethodDefinition((MethodDefinitionHandle)ctor).GetDeclaringType());
                    name = declaring.Name; ns = declaring.Namespace;
                    break;
                case HandleKind.MemberReference:
                    var parent = md.GetMemberReference((MemberReferenceHandle)ctor).Parent;
                    if (parent.Kind == HandleKind.TypeReference)
                    {
                        var tr = md.GetTypeReference((TypeReferenceHandle)parent);
                        name = tr.Name; ns = tr.Namespace;
                    }
                    else if (parent.Kind == HandleKind.TypeDefinition)
                    {
                        var td = md.GetTypeDefinition((TypeDefinitionHandle)parent);
                        name = td.Name; ns = td.Namespace;
                    }
                    else return false;
                    break;
                default:
                    return false;
            }
            return md.StringComparer.Equals(name, "AddressAttribute") && Array.IndexOf(DummyAttributeNamespaces, md.GetString(ns)) >= 0;
        }

        // DisplayFullName과 같은 표기: 네임스페이스.Outer.Inner (제네릭 arity 제거)
        private static string TypeDisplay(MetadataReader md, TypeDefinitionHandle handle)
        {
            var parts = new List<string>();
            var current = handle;
            string ns = "";
            while (!current.IsNil)
            {
                var td = md.GetTypeDefinition(current);
                parts.Add(StripArity(md.GetString(td.Name)));
                ns = md.GetString(td.Namespace);
                current = td.GetDeclaringType();
            }
            parts.Reverse();
            string name = string.Join(".", parts);
            return ns.Length > 0 ? ns + "." + name : name;
        }
    }

    private sealed class StringTypeProvider : ICustomAttributeTypeProvider<string>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSystemType() => "System.Type";
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeDefinition(handle).Name);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeReference(handle).Name);
        public string GetTypeFromSerializedName(string name) => name;
        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;
        public bool IsSystemType(string type) => type == "System.Type";
    }
}
