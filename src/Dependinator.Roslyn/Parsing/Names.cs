using Microsoft.CodeAnalysis;

namespace Dependinator.Roslyn.Parsing;

// Builds the model's node names from Roslyn symbols: "Module.Namespace.Type.Member(parameters)".
// "." separates the levels of a node name, so the dots of a solution or module name are
// written "*". All names are made here because a link's source and target must be spelled
// exactly like the nodes they refer to.
static class Names
{
    static readonly SymbolDisplayFormat MemberFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
    );

    static readonly SymbolDisplayFormat TypeNameFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
    );

    public static string GetSolutionName(string solutionPath)
    {
        return EncodeName(Path.GetFileName(solutionPath));
    }

    public static string GetModuleName(Compilation compilation)
    {
        var name = compilation.Options.ModuleName ?? compilation.AssemblyName;
        return SanitizeModuleName(name);
    }

    public static string GetModuleName(ISymbol typeSymbol)
    {
        var name = typeSymbol.ContainingModule?.Name ?? typeSymbol.ContainingAssembly?.Name;
        return SanitizeModuleName(name);
    }

    public static string GetFullTypeName(INamedTypeSymbol typeSymbol, string moduleName)
    {
        var fqTypeName = typeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        return ToFullTypeName(moduleName, fqTypeName);
    }

    public static (string FullTypeName, string FqTypeName) GetFullTypeNameAndTypeName(
        INamedTypeSymbol typeSymbol,
        string moduleName
    )
    {
        var fqTypeName = typeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        return (ToFullTypeName(moduleName, fqTypeName), fqTypeName);
    }

    public static string GetFullTypeName(INamedTypeSymbol typeSymbol)
    {
        var moduleName = GetModuleName(typeSymbol);
        return GetFullTypeName(typeSymbol, moduleName);
    }

    public static string GetFullNamespaceName(INamespaceSymbol ns, string moduleName)
    {
        var fqName = ns.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return ToFullTypeName(moduleName, fqName);
    }

    public static string GetFullMemberName(ISymbol symbol, string fullTypeName)
    {
        var memberName = symbol.ToDisplayString(MemberFormat).Replace(" ", "");
        // A static constructor displays like the parameterless instance constructor, "Type()"
        if (symbol is IMethodSymbol { MethodKind: MethodKind.StaticConstructor })
            memberName = $"static{memberName}";
        if (symbol is IMethodSymbol { MethodKind: MethodKind.Conversion } conversion)
            memberName = WithoutTargetTypeQualifiers(memberName, conversion);
        return $"{fullTypeName}.{memberName}";
    }

    // A conversion operator displays with its target type qualified, "implicitoperatorNs.Result(int)",
    // and the target's dots would make parent nodes for "implicitoperatorNs" inside the type, so the
    // target type is named alone: "implicitoperatorResult(int)". When the type also converts to
    // another type of that name, both keep their qualifiers, with "*" for "." as in module names:
    // "implicitoperatorNs*Result(int)".
    static string WithoutTargetTypeQualifiers(string memberName, IMethodSymbol conversion)
    {
        string targetType = ToMemberNameText(conversion.ReturnType, MemberFormat);
        int operatorEnd = memberName.IndexOf("operator", StringComparison.Ordinal) + "operator".Length;
        int targetIndex = memberName.IndexOf(targetType, operatorEnd, StringComparison.Ordinal);
        if (targetIndex < 0)
            return memberName;

        string targetName = HasTargetNameTwin(conversion)
            ? targetType.Replace('.', '*')
            : ToMemberNameText(conversion.ReturnType, TypeNameFormat);
        return memberName[..targetIndex] + targetName + memberName[(targetIndex + targetType.Length)..];
    }

    // The type converts to another type with the same name the same way, e.g. "explicit operator
    // A.Item" and "explicit operator B.Item", or Result<A.X> and Result<B.X>.
    static bool HasTargetNameTwin(IMethodSymbol conversion)
    {
        string targetName = ToMemberNameText(conversion.ReturnType, TypeNameFormat);
        return conversion
            .ContainingType.GetMembers(conversion.Name)
            .OfType<IMethodSymbol>()
            .Any(other =>
                !SymbolEqualityComparer.Default.Equals(other.ReturnType, conversion.ReturnType)
                && ToMemberNameText(other.ReturnType, TypeNameFormat) == targetName
            );
    }

    static string ToMemberNameText(ITypeSymbol type, SymbolDisplayFormat format) =>
        type.ToDisplayString(format).Replace(" ", "");

    public static string GetFullName(ISymbol symbol)
    {
        if (symbol is INamedTypeSymbol typeSymbol)
            return GetFullTypeName(typeSymbol);

        INamedTypeSymbol? declaringType = symbol.ContainingType;
        if (declaringType is null)
            throw new NotSupportedException($"Symbol not supported: {symbol}");

        var fullTypeName = GetFullTypeName(declaringType);
        return GetFullMemberName(symbol, fullTypeName);
    }

    public static string GetFullName<T>() => GetFullName(typeof(T));

    public static string GetFullName(Type type)
    {
        var moduleName = SanitizeModuleName(type.Module.Name);
        return ToFullTypeName(moduleName, type.FullName!);
    }

    static string SanitizeModuleName(string? moduleName)
    {
        return moduleName is null ? "global::" : EncodeName(moduleName);
    }

    // "." is the hierarchy separator in model node names, so literal dots in solution/module
    // names (e.g. "Dependinator.slnx", "Dependinator.Core") are encoded as "*" to keep the
    // name a single node level.
    static string EncodeName(string name)
    {
        return name.Replace(".", "*");
    }

    static string ToFullTypeName(string moduleName, string fullName)
    {
        fullName = fullName.TrimPrefix("global::").Replace("&", "").Replace(" ", "");
        return $"{moduleName}.{fullName}";
    }
}
