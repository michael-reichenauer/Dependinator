using Microsoft.CodeAnalysis;

namespace Dependinator.Roslyn.Parsing;

// Maps a Roslyn symbol to the model's node type (type, constructor, method, property, field or
// event), for member nodes and for the target type of links.
static class NodeTypes
{
    public static NodeType ToNodeType(ISymbol member) =>
        member switch
        {
            INamedTypeSymbol => NodeType.Type,
            IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } =>
                NodeType.ConstructorMember,
            IMethodSymbol => NodeType.MethodMember,
            IPropertySymbol => NodeType.PropertyMember,
            IFieldSymbol => NodeType.FieldMember,
            IEventSymbol => NodeType.EventMember,
            _ => NodeType.None,
        };
}
