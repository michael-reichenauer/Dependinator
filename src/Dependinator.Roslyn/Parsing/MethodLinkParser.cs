using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Dependinator.Roslyn.Parsing;

// Finds what a method or property uses: its return and parameter types and, by walking the
// syntax of its body with the semantic model, the types, methods, fields and properties named
// there. Links to ignored types and to the member's own type are left out.
static class MethodLinkParser
{
    public static IEnumerable<Link> ParseMethodLinks(
        IMethodSymbol member,
        string fullMethodName,
        Compilation compilation
    )
    {
        // Get link for method return type
        if (member.MethodKind is not (MethodKind.Constructor or MethodKind.StaticConstructor))
            foreach (var link in AddTypeLinks(member.ReturnType, member, fullMethodName))
                yield return link;

        // Get links for method parameters
        foreach (var parameter in member.Parameters)
        {
            foreach (var link in AddTypeLinks(parameter.Type, member, fullMethodName))
                yield return link;
        }

        // Parse links to method body field types/references and references to other types and methods
        foreach (var link in ParseBodyLinks(member, fullMethodName, compilation))
            yield return link;
    }

    public static IEnumerable<Link> ParsePropertyLinks(
        IPropertySymbol property,
        string fullPropertyName,
        Compilation compilation
    )
    {
        // Parse links from the get/set accessor bodies to referenced types and members
        foreach (var accessor in new[] { property.GetMethod, property.SetMethod })
        {
            if (accessor is null)
                continue;

            foreach (var link in ParseBodyLinks(accessor, fullPropertyName, compilation))
                yield return link;
        }
    }

    static IEnumerable<Link> ParseBodyLinks(IMethodSymbol member, string fullMethodName, Compilation compilation)
    {
        foreach (var syntaxRef in BodyDeclarations(member))
        {
            var syntax = syntaxRef.GetSyntax();
            IEnumerable<SyntaxNode> bodyNodes;
            if (syntax is BaseMethodDeclarationSyntax methodDeclaration)
                bodyNodes = GetMethodBodyNodes(methodDeclaration);
            else if (syntax is LocalFunctionStatementSyntax localFunction)
                bodyNodes = GetLocalFunctionBodyNodes(localFunction);
            else if (syntax is AccessorDeclarationSyntax accessor)
                bodyNodes = GetAccessorBodyNodes(accessor);
            else if (syntax is ArrowExpressionClauseSyntax arrowExpression)
                bodyNodes = [arrowExpression.Expression];
            else
                continue;

            var semanticModel = Compiler.GetSemanticModel(compilation, syntax.SyntaxTree);

            foreach (var bodyNode in bodyNodes)
            {
                foreach (var node in bodyNode.DescendantNodesAndSelf())
                {
                    IEnumerable<Link> bodyLinks = ParseSyntaxNodeLinks(node, member, fullMethodName, semanticModel);
                    foreach (var bodyLink in bodyLinks)
                        yield return bodyLink;
                }
            }
        }
    }

    static IEnumerable<Link> ParseSyntaxNodeLinks(
        SyntaxNode node,
        IMethodSymbol member,
        string fullMethodName,
        SemanticModel semanticModel
    )
    {
        return node switch
        {
            VariableDeclarationSyntax variableDeclaration => AddTypeLinks(
                semanticModel.GetTypeInfo(variableDeclaration.Type).Type,
                member,
                fullMethodName
            ),

            ForEachStatementSyntax forEachStatement => AddTypeLinks(
                semanticModel.GetTypeInfo(forEachStatement.Type).Type,
                member,
                fullMethodName
            ),

            CatchDeclarationSyntax catchDeclaration when catchDeclaration.Type is not null => AddTypeLinks(
                semanticModel.GetTypeInfo(catchDeclaration.Type).Type,
                member,
                fullMethodName
            ),

            InvocationExpressionSyntax invocation => AddSymbolLink(
                semanticModel.GetSymbolInfo(invocation).Symbol,
                member,
                fullMethodName
            ),

            ObjectCreationExpressionSyntax objectCreation => AddSymbolLink(
                semanticModel.GetSymbolInfo(objectCreation).Symbol,
                member,
                fullMethodName
            ),

            ImplicitObjectCreationExpressionSyntax implicitObjectCreation => AddSymbolLink(
                semanticModel.GetSymbolInfo(implicitObjectCreation).Symbol,
                member,
                fullMethodName
            ),

            ConstructorInitializerSyntax constructorInitializer => AddSymbolLink(
                semanticModel.GetSymbolInfo(constructorInitializer).Symbol,
                member,
                fullMethodName
            ),

            IdentifierNameSyntax identifierName => AddSymbolLink(
                semanticModel.GetSymbolInfo(identifierName).Symbol,
                member,
                fullMethodName
            ),

            MemberAccessExpressionSyntax memberAccess => AddSymbolLink(
                semanticModel.GetSymbolInfo(memberAccess).Symbol,
                member,
                fullMethodName
            ),

            MemberBindingExpressionSyntax memberBinding => AddSymbolLink(
                semanticModel.GetSymbolInfo(memberBinding).Symbol,
                member,
                fullMethodName
            ),
            _ => [],
        };
    }

    static IEnumerable<Link> AddTypeLinks(ITypeSymbol? type, IMethodSymbol member, string fullMethodName)
    {
        if (
            type is not INamedTypeSymbol namedType
            || IgnoredTypes.IsIgnored(namedType)
            || SymbolEqualityComparer.Default.Equals(namedType.OriginalDefinition, member.ContainingType)
        )
            yield break;

        yield return LinkParser.Parse(fullMethodName, namedType);
    }

    static IEnumerable<Link> AddSymbolLink(ISymbol? symbol, IMethodSymbol member, string fullMethodName)
    {
        if (symbol is null)
            yield break;
        var isOwnGeneratedMember = IsOwnGeneratedMember(symbol, member);

        if (symbol is IFieldSymbol fieldSymbol) // Method field
        {
            if (fieldSymbol.ContainingType is INamedTypeSymbol fieldType && IgnoredTypes.IsIgnored(fieldType))
                yield break;

            foreach (var fieldTypeLink in AddTypeLinks(fieldSymbol.Type, member, fullMethodName))
                yield return fieldTypeLink;

            if (!isOwnGeneratedMember)
                yield return LinkParser.Parse(fullMethodName, fieldSymbol);
        }

        if (symbol is IPropertySymbol propertySymbol) // Method property access
        {
            if (propertySymbol.ContainingType is INamedTypeSymbol propertyType && IgnoredTypes.IsIgnored(propertyType))
                yield break;

            foreach (var propertyTypeLink in AddTypeLinks(propertySymbol.Type, member, fullMethodName))
                yield return propertyTypeLink;

            if (!isOwnGeneratedMember)
                yield return LinkParser.Parse(fullMethodName, propertySymbol);
        }

        if (symbol is IMethodSymbol methodSymbol) // Method call to other method
        {
            if (methodSymbol.MethodKind == MethodKind.LocalFunction)
                yield break;

            var invokedMethodSymbol = methodSymbol;

            foreach (var genericTypeArg in invokedMethodSymbol.TypeArguments)
            {
                foreach (var genericTypeLink in AddTypeLinks(genericTypeArg, member, fullMethodName))
                    yield return genericTypeLink;
            }

            methodSymbol = methodSymbol.OriginalDefinition;

            if (methodSymbol.IsImplicitlyDeclared && methodSymbol.MethodKind == MethodKind.Constructor)
                yield break;
            if (methodSymbol.ContainingType is INamedTypeSymbol methodType && IgnoredTypes.IsIgnored(methodType))
                yield break;

            if (!isOwnGeneratedMember)
                yield return LinkParser.Parse(fullMethodName, methodSymbol);

            foreach (var returnTypeLink in AddTypeLinks(methodSymbol.ReturnType, member, fullMethodName))
                yield return returnTypeLink;

            foreach (var parameter in methodSymbol.Parameters)
            {
                foreach (var parameterTypeLink in AddTypeLinks(parameter.Type, member, fullMethodName))
                    yield return parameterTypeLink;
            }
        }
    }

    // A partial method's body is in its implementation, which the user writes for a hook a
    // generator declares; a generator's implementation (of a [GeneratedRegex] method) is not
    // the user's code.
    static IEnumerable<SyntaxReference> BodyDeclarations(IMethodSymbol member) =>
        member.PartialImplementationPart is { } implementation
            ? member.DeclaringSyntaxReferences.Concat(
                implementation.DeclaringSyntaxReferences.Where(r => !GeneratedCode.IsGeneratorOutput(r.SyntaxTree))
            )
            : member.DeclaringSyntaxReferences;

    // A generated member has no node and links to it go to its type (LinkParser), which would be
    // a link from a member to its own type when the type uses its own generated member. The links
    // to the types the generated member uses stay.
    static bool IsOwnGeneratedMember(ISymbol symbol, IMethodSymbol member) =>
        symbol is IFieldSymbol or IPropertySymbol or IMethodSymbol or IEventSymbol
        && SymbolEqualityComparer.Default.Equals(symbol.ContainingType?.OriginalDefinition, member.ContainingType)
        && GeneratedCode.IsGenerated(symbol.OriginalDefinition);

    static IEnumerable<SyntaxNode> GetMethodBodyNodes(BaseMethodDeclarationSyntax methodDeclaration)
    {
        if (methodDeclaration.Body is not null)
            yield return methodDeclaration.Body;
        if (methodDeclaration.ExpressionBody is not null)
            yield return methodDeclaration.ExpressionBody.Expression;
    }

    static IEnumerable<SyntaxNode> GetLocalFunctionBodyNodes(LocalFunctionStatementSyntax localFunction)
    {
        if (localFunction.Body is not null)
            yield return localFunction.Body;
        if (localFunction.ExpressionBody is not null)
            yield return localFunction.ExpressionBody.Expression;
    }

    static IEnumerable<SyntaxNode> GetAccessorBodyNodes(AccessorDeclarationSyntax accessor)
    {
        if (accessor.Body is not null)
            yield return accessor.Body;
        if (accessor.ExpressionBody is not null)
            yield return accessor.ExpressionBody.Expression;
    }
}
