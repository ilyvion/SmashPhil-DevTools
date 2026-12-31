using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DevTools.Analyzer;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DefsSourceFilterAnalyzer : DiagnosticAnalyzer
{
  public const string DiagnosticId = "DT0010";

  private static readonly DiagnosticDescriptor Rule = new(
    DiagnosticId,
    "DefsSource must identify a valid filter",
    "Def filter for '{0}' is invalid: {1}",
    "Usage",
    DiagnosticSeverity.Error,
    isEnabledByDefault: true,
    description: "The filter that DefsSource names must be a static, non-generic method without overloads that takes " +
                 "the def and returns bool.");

  public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

  public override void Initialize(AnalysisContext context)
  {
    context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze |
                                           GeneratedCodeAnalysisFlags.ReportDiagnostics);
    context.EnableConcurrentExecution();

    context.RegisterCompilationStartAction(startContext =>
    {
      INamedTypeSymbol source = startContext.Compilation.GetTypeByMetadataName("DevTools.Testing.DefsSourceAttribute");
      if (source is null)
        return;

      startContext.RegisterSymbolAction(symbolContext => AnalyzeMethod(symbolContext, source), SymbolKind.Method);
    });
  }

  private static void AnalyzeMethod(SymbolAnalysisContext context, INamedTypeSymbol source)
  {
    IMethodSymbol method = (IMethodSymbol)context.Symbol;
    foreach (IParameterSymbol parameter in method.Parameters)
    {
      // Only the constructor with a filter has three parameters: its type, its name and the package ids.
      AttributeData attribute = FixtureAnalyzerUtility.GetAttribute(parameter, source);
      if (attribute is null || attribute.ConstructorArguments.Length != 3)
        continue;

      TypedConstant type = attribute.ConstructorArguments[0];
      TypedConstant name = attribute.ConstructorArguments[1];
      if (type.Kind == TypedConstantKind.Error || name.Kind == TypedConstantKind.Error)
        continue;

      string reason = ValidateFilter(context.Compilation, type.Value as INamedTypeSymbol, name.Value as string,
        parameter.Type);
      if (reason != null)
      {
        Location location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ??
                            parameter.Locations[0];
        context.ReportDiagnostic(Diagnostic.Create(Rule, location, parameter.Name, reason));
      }
    }
  }

  private static string ValidateFilter(Compilation compilation, INamedTypeSymbol filterType, string name,
    ITypeSymbol defType)
  {
    if (string.IsNullOrEmpty(name))
      return "the method name must not be null or empty";
    if (filterType is null || filterType.IsUnboundGenericType)
      return "the filter's type must identify a constructed named type";

    for (INamedTypeSymbol current = filterType; current != null; current = current.BaseType)
    {
      IMethodSymbol filter = null;
      foreach (ISymbol member in current.GetMembers(name))
      {
        if (member is not IMethodSymbol { MethodKind: MethodKind.Ordinary } candidate)
          continue;
        if (filter != null)
          return "the filter method must not have overloads";
        filter = candidate;
      }
      if (filter is null)
        continue;

      if (!filter.IsStatic || filter.IsGenericMethod)
        return "the filter method must be static and non-generic";
      if (filter.ReturnType.SpecialType != SpecialType.System_Boolean)
        return "the filter method must return bool";
      if (filter.Parameters.Length != 1 || !AcceptsDef(compilation, defType, filter.Parameters[0].Type))
        return $"the filter method must take one parameter that accepts a {defType.Name}";
      return null;
    }
    return "no method with that name exists on the filter's type";
  }

  private static bool AcceptsDef(Compilation compilation, ITypeSymbol defType, ITypeSymbol filterParameterType)
  {
    // The compiler reports types that it can't resolve.
    if (defType.TypeKind == TypeKind.Error || filterParameterType.TypeKind == TypeKind.Error)
      return true;
    CommonConversion conversion = compilation.ClassifyCommonConversion(defType, filterParameterType);
    return conversion.IsIdentity || conversion.IsReference;
  }
}
