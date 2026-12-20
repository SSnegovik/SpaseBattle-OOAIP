using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace SpaceBattle2026.Generators;

[Generator]
public sealed class AdapterGenerator : IIncrementalGenerator
{
    private const string GenerateAdapterAttributeName = "SpaceBattle2026.Core.GenerateAdapterAttribute";
    private const string GenerateCommandAttributeName = "SpaceBattle2026.Core.GenerateCommandAttribute";
    private const string ComputedAttributeName = "SpaceBattle2026.Core.ComputedAttribute";
    private const string DependencyAttributeName = "SpaceBattle2026.Core.DependencyAttribute";

    // Шаблоны лежат в Templates/*.txt и встроены в сборку генератора.
    private static readonly TemplateEngine Templates = new();

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var adapterContracts = context.SyntaxProvider.ForAttributeWithMetadataName(
            GenerateAdapterAttributeName,
            static (_, _) => true,
            static (syntax, _) => (INamedTypeSymbol)syntax.TargetSymbol);

        var commandTypes = context.SyntaxProvider.ForAttributeWithMetadataName(
            GenerateCommandAttributeName,
            static (_, _) => true,
            static (syntax, _) => (INamedTypeSymbol)syntax.TargetSymbol);

        var input = context.CompilationProvider
            .Combine(adapterContracts.Collect())
            .Combine(commandTypes.Collect());

        context.RegisterSourceOutput(input, static (output, data) =>
            Emit(output, data.Left.Left, data.Left.Right, data.Right));
    }

    private static void Emit(
        SourceProductionContext output,
        Compilation compilation,
        ImmutableArray<INamedTypeSymbol> adapterContracts,
        ImmutableArray<INamedTypeSymbol> commandTypes)
    {
        var strategyLinks = compilation.Assembly.GetAttributes()
            .Where(static attribute => attribute.AttributeClass!.ToDisplayString() == DependencyAttributeName)
            .Select(static attribute => (
                Contract: (INamedTypeSymbol)attribute.ConstructorArguments[0].Value!,
                PropertyName: (string)attribute.ConstructorArguments[1].Value!,
                Strategy: (INamedTypeSymbol)attribute.ConstructorArguments[2].Value!))
            .OrderBy(static dep => $"{dep.Contract.Name}.{dep.PropertyName}", StringComparer.Ordinal)
            .ToArray();

        if (adapterContracts.Length + commandTypes.Length + strategyLinks.Length == 0)
            return;

        var catalog = new StringBuilder();
        foreach (var contract in adapterContracts.OrderBy(static symbol => symbol.ToDisplayString(), StringComparer.Ordinal))
        {
            var (hintName, source, adapterRegistrations) = EmitAdapter(compilation, contract);
            output.AddSource(hintName, source);
            catalog.Append(adapterRegistrations);
        }

        for (var i = 0; i < strategyLinks.Length; i++)
        {
            var (contract, propertyName, strategy) = strategyLinks[i];
            catalog.AppendLine(Render(
                "StrategyRegistration",
                ("VariableName", $"strategy{i}"),
                ("StrategyType", strategy.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)),
                ("Key", $"{contract.Name}.{propertyName}")));
        }

        foreach (var command in commandTypes.OrderBy(static symbol => symbol.ToDisplayString(), StringComparer.Ordinal))
            catalog.AppendLine(EmitCommandRegistration(command));

        output.AddSource("GeneratedCatalog.g.cs", Render(
            "GeneratedCatalog",
            ("Namespace", compilation.AssemblyName!),
            ("Registrations", catalog.ToString().TrimEnd())));
    }

    private static (string HintName, string Source, string Registrations) EmitAdapter(
        Compilation compilation,
        INamedTypeSymbol contract)
    {
        var ns = contract.ContainingNamespace.ToDisplayString();
        var stem = TrimInterfacePrefix(contract.Name);
        var contractType = contract.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var factoryInterfaceName = $"I{stem}AdapterFactory";
        var factoryInterfaceType = $"global::{ns}.{factoryInterfaceName}";
        var existingFactory = compilation.GetTypeByMetadataName($"{ns}.{factoryInterfaceName}");

        var propertyMembers = new StringBuilder();
        var catalog = new StringBuilder();
        catalog.AppendLine(Render(
            "AdapterFactoryRegistration",
            ("ContractName", contract.Name),
            ("Namespace", ns),
            ("Stem", stem)));

        foreach (var property in contract.GetMembers().OfType<IPropertySymbol>())
        {
            var key = $"{contract.Name}.{property.Name}";
            var type = property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var writable = property.SetMethod is not null;

            propertyMembers.AppendLine(Render(
                writable ? "AdapterPropertyWritable" : "AdapterPropertyReadOnly",
                ("Type", type),
                ("PropertyName", property.Name),
                ("Key", key)));

            if (HasMarker(property, ComputedAttributeName))
                continue;

            catalog.AppendLine(Render(
                "PropertyReadRegistration",
                ("Key", key),
                ("PropertyName", property.Name)));

            if (writable)
            {
                catalog.AppendLine(Render(
                    "PropertyWriteRegistration",
                    ("Key", key),
                    ("PropertyName", property.Name)));
            }
        }

        var factoryContract = existingFactory is null
            ? Render(
                "AdapterFactoryInterface",
                ("FactoryInterfaceName", factoryInterfaceName),
                ("ContractType", contractType))
            : string.Empty;

        var source = Render(
            "AdapterFile",
            ("Namespace", ns),
            ("FactoryContract", factoryContract),
            ("Stem", stem),
            ("ContractType", contractType),
            ("FactoryInterfaceType", factoryInterfaceType),
            ("PropertyMembers", propertyMembers.ToString().TrimEnd()));

        return ($"{stem}Adapter.g.cs", source, catalog.ToString());
    }

    private static string EmitCommandRegistration(INamedTypeSymbol command)
    {
        var commandType = command.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var constructor = command.InstanceConstructors[0];
        var adapterIndex = 0;
        var resolvedArguments = new List<string>();
        foreach (var parameter in constructor.Parameters)
        {
            if (HasMarker(parameter.Type, GenerateAdapterAttributeName))
            {
                var ns = parameter.Type.ContainingNamespace.ToDisplayString();
                var stem = TrimInterfacePrefix(parameter.Type.Name);
                resolvedArguments.Add(
                    $"active.Resolve<global::{ns}.I{stem}AdapterFactory>(\"{parameter.Type.Name}.AdapterFactory\").Create((global::SpaceBattle2026.Core.IGameItem)args[{adapterIndex++}])");
            }
            else
            {
                var type = parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                resolvedArguments.Add($"active.Resolve<{type}>(\"{parameter.Type.Name}\")");
            }
        }

        return Render(
            "CommandRegistration",
            ("CommandName", command.Name),
            ("CommandType", commandType),
            ("ConstructorArguments", string.Join(", ", resolvedArguments)));
    }

    private static string Render(string templateName, params (string Key, string Value)[] values) =>
        Templates.Render(
            templateName,
            values.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal));

    private static string TrimInterfacePrefix(string interfaceName) =>
        Regex.Replace(interfaceName, "^I(?=[A-Z])", string.Empty);

    private static bool HasMarker(ISymbol symbol, string attributeName) =>
        symbol.GetAttributes().Any(attribute => attribute.AttributeClass!.ToDisplayString() == attributeName);
}
