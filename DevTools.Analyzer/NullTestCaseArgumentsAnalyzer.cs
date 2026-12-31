using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DevTools.Analyzer;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NullTestCaseArgumentsAnalyzer : DiagnosticAnalyzer
{
  public const string DiagnosticId = "DT0008";

  private static readonly DiagnosticDescriptor Rule = new(
    DiagnosticId,
    "TestCase and Parameters argument arrays must not be null",
    "'{0}' has a {1} with a null argument array; use an empty array or an array containing the intended arguments",
    "Usage",
    DiagnosticSeverity.Error,
    isEnabledByDefault: true,
    description: "TestCaseAttribute and ParametersAttribute require a non-null argument array. " +
                 "Empty arrays and individual null arguments are allowed.");

  public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

  public override void Initialize(AnalysisContext context)
  {
    context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze |
                                           GeneratedCodeAnalysisFlags.ReportDiagnostics);
    context.EnableConcurrentExecution();

    context.RegisterCompilationStartAction(startContext =>
    {
      INamedTypeSymbol testCase = startContext.Compilation.GetTypeByMetadataName("DevTools.Testing.TestCaseAttribute");
      INamedTypeSymbol parameters =
        startContext.Compilation.GetTypeByMetadataName("DevTools.Testing.ParametersAttribute");
      if (testCase is null && parameters is null)
        return;

      startContext.RegisterSymbolAction(symbolContext => AnalyzeMethod(symbolContext, testCase, parameters),
        SymbolKind.Method);
    });
  }

  private static void AnalyzeMethod(SymbolAnalysisContext context, INamedTypeSymbol testCase,
    INamedTypeSymbol parameters)
  {
    IMethodSymbol method = (IMethodSymbol)context.Symbol;
    AnalyzeAttributes(context, method, method, testCase, "TestCase");
    foreach (IParameterSymbol parameter in method.Parameters)
    {
      AnalyzeAttributes(context, method, parameter, parameters, "Parameters attribute");
    }
  }

  private static void AnalyzeAttributes(SymbolAnalysisContext context, IMethodSymbol method, ISymbol symbol,
    INamedTypeSymbol attributeType, string attributeName)
  {
    if (attributeType is null)
      return;

    foreach (AttributeData attribute in symbol.GetAttributes())
    {
      if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType) ||
          attribute.ConstructorArguments.Length != 1)
        continue;

      TypedConstant arguments = attribute.ConstructorArguments[0];
      if (arguments.Kind == TypedConstantKind.Array && arguments.IsNull)
      {
        Location location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ??
                            method.Locations[0];
        context.ReportDiagnostic(Diagnostic.Create(Rule, location, method.ToDisplayString(),
          attributeName));
      }
    }
  }
}
