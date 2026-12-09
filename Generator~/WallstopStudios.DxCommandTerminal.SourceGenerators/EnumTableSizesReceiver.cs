namespace WallstopStudios.DxCommandTerminal.SourceGenerators
{
    using System;
    using System.Collections.Generic;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    internal sealed class EnumTableSizesReceiver : ISyntaxReceiver
    {
        public readonly List<AttributeSyntax> Candidates = new List<AttributeSyntax>();

        public void OnVisitSyntaxNode(SyntaxNode syntaxNode)
        {
            /*
               Every candidate on an enum declaration is collected: the
               attribute targets enums, so this is the only cheap structural
               gate - aliases such as [Sizes] carry none of the written name,
               and semantic resolution in Execute settles the exact
               attribute. Enum declarations carry few attributes, so the
               candidate list stays small.
            */
            if (syntaxNode is AttributeSyntax attribute && attribute.FirstAncestorOrSelf<EnumDeclarationSyntax>() != null)
            {
                Candidates.Add(attribute);
            }
        }
    }
}
