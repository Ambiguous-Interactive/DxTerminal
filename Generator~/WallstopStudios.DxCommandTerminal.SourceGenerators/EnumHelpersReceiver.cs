namespace WallstopStudios.DxCommandTerminal.SourceGenerators
{
    using System.Collections.Generic;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    internal sealed class EnumHelpersReceiver : ISyntaxReceiver
    {
        public bool HasAssemblyAttributes { get; private set; }

        public readonly List<EnumDeclarationSyntax> Candidates = new List<EnumDeclarationSyntax>();

        public void OnVisitSyntaxNode(SyntaxNode syntaxNode)
        {
            if (syntaxNode is EnumDeclarationSyntax declaration && 0 < declaration.AttributeLists.Count)
            {
                Candidates.Add(declaration);
            }
            else if (syntaxNode is AttributeListSyntax list && list.Target?.Identifier.IsKind(SyntaxKind.AssemblyKeyword) == true)
            {
                HasAssemblyAttributes = true;
            }
        }
    }
}
