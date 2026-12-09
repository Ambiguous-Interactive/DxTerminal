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
               Cheap substring gate first: semantic resolution below settles
               the exact attribute, so candidate cost is one string search on
               the written name ([GenerateTableSizes],
               [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes],
               and the Attribute-suffixed spellings all match).
            */
            if (syntaxNode is AttributeSyntax attribute)
            {
                string written = attribute.Name?.ToString();
                if (written != null && 0 <= written.IndexOf("GenerateTableSizes", StringComparison.Ordinal))
                {
                    Candidates.Add(attribute);
                }
            }
        }
    }
}
