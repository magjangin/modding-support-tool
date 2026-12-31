using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ModdingSupportTool.Core.Reference;

public sealed partial class ReferenceIndex
{
    private sealed class QueryMatcher
    {
        private static readonly Regex CollapseWildcardsRegex = new(@"\*{2,}", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

        private readonly string _query;
        private readonly string[] _terms;
        private readonly Regex? _wildcard;

        private QueryMatcher(string query)
        {
            _query = query;
            _terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (query.IndexOfAny(new[] { '*', '?' }) >= 0)
            {
                // 연속된 와일드카드(**)는 단일 .*로 합쳐 정규식 역추적(ReDoS)을 줄이고 타임아웃을 건다.
                string collapsed = CollapseWildcardsRegex.Replace(query, "*");
                string pattern = "^" + Regex.Escape(collapsed).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
                _wildcard = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
            }
        }

        public static QueryMatcher? Create(string? query) =>
            string.IsNullOrWhiteSpace(query) ? null : new QueryMatcher(query.Trim());

        public int Score(string candidate)
        {
            if (_wildcard != null)
            {
                try { return _wildcard.IsMatch(candidate) ? 60 : 0; }
                catch (RegexMatchTimeoutException) { return 0; }
            }

            if (_terms.Length > 1)
            {
                return _terms.All(t => candidate.Contains(t, StringComparison.OrdinalIgnoreCase)) ? 40 : 0;
            }

            if (candidate.Equals(_query, StringComparison.Ordinal)) return 100;
            if (candidate.Equals(_query, StringComparison.OrdinalIgnoreCase)) return 98;
            if (candidate.EndsWith("." + _query, StringComparison.OrdinalIgnoreCase)) return 90;
            if (candidate.StartsWith(_query, StringComparison.OrdinalIgnoreCase)) return 70;

            int idx = candidate.IndexOf(_query, StringComparison.OrdinalIgnoreCase);
            return idx >= 0 ? 50 - Math.Min(20, idx) : 0;
        }
    }

    /// <summary>타입·멤버 선언만 훑는다. 메서드 본문 안으로는 내려가지 않는다.</summary>
    private sealed class IndexWalker : CSharpSyntaxWalker
    {
        private readonly SyntaxTree _tree;
        private readonly string _module;
        private readonly string _relativePath;
        private readonly Dictionary<ReferenceType, SyntaxNode>? _nodeMap;
        private readonly List<string> _namespaces = new();
        private readonly Stack<ReferenceType> _typeStack = new();

        public IndexWalker(SyntaxTree tree, string module, string relativePath, Dictionary<ReferenceType, SyntaxNode>? nodeMap)
        {
            _tree = tree;
            _module = module;
            _relativePath = relativePath;
            _nodeMap = nodeMap;
        }

        public List<ReferenceType> Types { get; } = new();

        public override void VisitNamespaceDeclaration(NamespaceDeclarationSyntax node)
        {
            _namespaces.Add(node.Name.ToString());
            base.VisitNamespaceDeclaration(node);
            _namespaces.RemoveAt(_namespaces.Count - 1);
        }

        public override void VisitFileScopedNamespaceDeclaration(FileScopedNamespaceDeclarationSyntax node)
        {
            _namespaces.Add(node.Name.ToString());
            base.VisitFileScopedNamespaceDeclaration(node);
            _namespaces.RemoveAt(_namespaces.Count - 1);
        }

        public override void VisitClassDeclaration(ClassDeclarationSyntax node) => VisitType(node, "class", node.TypeParameterList, () => base.VisitClassDeclaration(node));
        public override void VisitStructDeclaration(StructDeclarationSyntax node) => VisitType(node, "struct", node.TypeParameterList, () => base.VisitStructDeclaration(node));
        public override void VisitInterfaceDeclaration(InterfaceDeclarationSyntax node) => VisitType(node, "interface", node.TypeParameterList, () => base.VisitInterfaceDeclaration(node));
        public override void VisitEnumDeclaration(EnumDeclarationSyntax node) => VisitType(node, "enum", null, () => base.VisitEnumDeclaration(node));

        public override void VisitRecordDeclaration(RecordDeclarationSyntax node)
        {
            string kind = node.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "record struct" : "record";
            VisitType(node, kind, node.TypeParameterList, () => base.VisitRecordDeclaration(node));
        }

        public override void VisitDelegateDeclaration(DelegateDeclarationSyntax node)
        {
            string declaration = Squash($"{Mods(node.Modifiers)}delegate {node.ReturnType} {node.Identifier.Text}{node.TypeParameterList}{node.ParameterList}");
            AddType(node, node.Identifier.Text, node.TypeParameterList, "delegate", declaration, node.Modifiers);
        }

        private void VisitType(BaseTypeDeclarationSyntax node, string kind, TypeParameterListSyntax? typeParameters, Action visitChildren)
        {
            string keyword = kind;
            string declaration = Squash($"{Mods(node.Modifiers)}{keyword} {node.Identifier.Text}{typeParameters}{(node.BaseList != null ? " " + node.BaseList : "")}");
            var type = AddType(node, node.Identifier.Text, typeParameters, kind, declaration, node.Modifiers);

            _typeStack.Push(type);
            visitChildren();
            _typeStack.Pop();
        }

        private ReferenceType AddType(SyntaxNode node, string name, TypeParameterListSyntax? typeParameters, string kind, string declaration, SyntaxTokenList modifiers)
        {
            string own = name + (typeParameters != null ? Squash(typeParameters.ToString()) : "");
            string? declaring = _typeStack.Count > 0 ? _typeStack.Peek().DisplayName : FindNestedInComment(node);

            var type = new ReferenceType
            {
                Module = _module,
                Namespace = string.Join(".", _namespaces),
                Name = name,
                DisplayName = declaring != null ? declaring + "." + own : own,
                Kind = kind,
                Declaration = declaration,
                RelativePath = _relativePath,
                Line = LineOf(node),
                IsPublic = modifiers.Any(SyntaxKind.PublicKeyword)
            };

            Types.Add(type);
            _nodeMap?.Add(type, node);
            return type;
        }

        // SignatureDumper 스켈레톤은 중첩 타입을 별도 파일에 쓰고 "// Nested in: Outer" 주석을 남긴다.
        private static string? FindNestedInComment(SyntaxNode node)
        {
            foreach (var trivia in node.GetLeadingTrivia())
            {
                if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)) continue;
                string text = trivia.ToString();
                const string marker = "// Nested in:";
                if (text.StartsWith(marker, StringComparison.Ordinal)) return text[marker.Length..].Trim();
            }
            return null;
        }

        public override void VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            string name = node.ExplicitInterfaceSpecifier != null ? $"{node.ExplicitInterfaceSpecifier.Name}.{node.Identifier.Text}" : node.Identifier.Text;
            AddMember(node, name, MemberKind.Method, node.Modifiers,
                $"{Mods(node.Modifiers)}{node.ReturnType} {name}{node.TypeParameterList}{node.ParameterList}");
        }

        public override void VisitConstructorDeclaration(ConstructorDeclarationSyntax node) =>
            AddMember(node, node.Identifier.Text, MemberKind.Constructor, node.Modifiers,
                $"{Mods(node.Modifiers)}{node.Identifier.Text}{node.ParameterList}");

        public override void VisitPropertyDeclaration(PropertyDeclarationSyntax node) =>
            AddMember(node, node.Identifier.Text, MemberKind.Property, node.Modifiers,
                $"{Mods(node.Modifiers)}{node.Type} {node.Identifier.Text} {Accessors(node.AccessorList, node.ExpressionBody)}");

        public override void VisitIndexerDeclaration(IndexerDeclarationSyntax node) =>
            AddMember(node, "this", MemberKind.Indexer, node.Modifiers,
                $"{Mods(node.Modifiers)}{node.Type} this{node.ParameterList} {Accessors(node.AccessorList, node.ExpressionBody)}");

        public override void VisitEventDeclaration(EventDeclarationSyntax node) =>
            AddMember(node, node.Identifier.Text, MemberKind.Event, node.Modifiers,
                $"{Mods(node.Modifiers)}event {node.Type} {node.Identifier.Text}");

        public override void VisitEventFieldDeclaration(EventFieldDeclarationSyntax node)
        {
            foreach (var variable in node.Declaration.Variables)
            {
                AddMember(node, variable.Identifier.Text, MemberKind.Event, node.Modifiers,
                    $"{Mods(node.Modifiers)}event {node.Declaration.Type} {variable.Identifier.Text}");
            }
        }

        public override void VisitFieldDeclaration(FieldDeclarationSyntax node)
        {
            bool isConst = node.Modifiers.Any(SyntaxKind.ConstKeyword);
            foreach (var variable in node.Declaration.Variables)
            {
                string value = isConst && variable.Initializer != null ? " = " + Truncate(Squash(variable.Initializer.Value.ToString()), 80) : "";
                AddMember(node, variable.Identifier.Text, MemberKind.Field, node.Modifiers,
                    $"{Mods(node.Modifiers)}{node.Declaration.Type} {variable.Identifier.Text}{value}");
            }
        }

        public override void VisitEnumMemberDeclaration(EnumMemberDeclarationSyntax node) =>
            AddMember(node, node.Identifier.Text, MemberKind.EnumMember, default,
                node.Identifier.Text + (node.EqualsValue != null ? " " + Squash(node.EqualsValue.ToString()) : ""));

        public override void VisitOperatorDeclaration(OperatorDeclarationSyntax node) =>
            AddMember(node, "operator " + node.OperatorToken.Text, MemberKind.Operator, node.Modifiers,
                $"{Mods(node.Modifiers)}{node.ReturnType} operator {node.OperatorToken.Text}{node.ParameterList}");

        public override void VisitConversionOperatorDeclaration(ConversionOperatorDeclarationSyntax node) =>
            AddMember(node, $"{node.ImplicitOrExplicitKeyword.Text} operator", MemberKind.Operator, node.Modifiers,
                $"{Mods(node.Modifiers)}{node.ImplicitOrExplicitKeyword.Text} operator {node.Type}{node.ParameterList}");

        public override void VisitDestructorDeclaration(DestructorDeclarationSyntax node)
        {
            // 소멸자는 모드에서 쓰지 않으므로 색인하지 않는다.
        }

        private void AddMember(SyntaxNode node, string name, MemberKind kind, SyntaxTokenList modifiers, string signature)
        {
            if (_typeStack.Count == 0) return;
            var owner = _typeStack.Peek();
            owner.Members.Add(new ReferenceMember
            {
                Owner = owner,
                Name = name,
                Kind = kind,
                Signature = Squash(signature),
                Line = LineOf(node),
                IsStatic = modifiers.Any(SyntaxKind.StaticKeyword) || modifiers.Any(SyntaxKind.ConstKeyword)
            });
        }

        private int LineOf(SyntaxNode node) => _tree.GetLineSpan(node.Span).StartLinePosition.Line + 1;

        private static string Accessors(AccessorListSyntax? list, ArrowExpressionClauseSyntax? expressionBody)
        {
            if (list == null) return expressionBody != null ? "{ get; }" : "";
            return "{ " + string.Join(" ", list.Accessors.Select(a => Mods(a.Modifiers) + a.Keyword.Text + ";")) + " }";
        }
    }
}
