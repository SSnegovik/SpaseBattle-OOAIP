using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SpaceBattle2026.Core;

public interface IPlayerProgram
{
    IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot);
}

public interface IPlayerProgramHandle : IPlayerProgram, IDisposable;

public sealed record ProgramRunResult(
    bool Succeeded,
    IPlayerProgramHandle? Session,
    IReadOnlyList<string> Errors)
{
    public static ProgramRunResult Success(IPlayerProgramHandle session) =>
        new(true, session, []);

    public static ProgramRunResult Failure(IReadOnlyList<string> errors) =>
        new(false, null, errors);
}

public interface IProgramRunner
{
    IReadOnlySet<string> SupportedLanguages { get; }
    ProgramRunResult Launch(string language, string sourceCode);
}

public sealed class RoslynProgramRunner : IProgramRunner
{
    public const string DefaultLanguage = "C#/.NET";

    private static readonly HashSet<string> Languages = new(StringComparer.OrdinalIgnoreCase) { DefaultLanguage };
    private static readonly MetadataReference[] MetadataReferences = LoadReferences();

    public IReadOnlySet<string> SupportedLanguages => Languages;

    public ProgramRunResult Launch(string language, string sourceCode)
    {
        if (!Languages.Contains(language))
            return ProgramRunResult.Failure([$"Unsupported language '{language}'. Supported language: {DefaultLanguage}."]);

        if (string.IsNullOrWhiteSpace(sourceCode))
            return ProgramRunResult.Failure(["Program source code cannot be empty."]);

        var syntaxTree = CSharpSyntaxTree.ParseText(sourceCode);
        var compilation = CSharpCompilation.Create(
            assemblyName: $"PlayerProgram_{Guid.NewGuid():N}",
            syntaxTrees: [syntaxTree],
            references: MetadataReferences,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        if (!emit.Success)
        {
            var errors = emit.Diagnostics
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(diagnostic => diagnostic.ToString())
                .ToArray();
            return ProgramRunResult.Failure(errors);
        }

        stream.Position = 0;
        var context = new IsolatedProgramLoadContext();
        try
        {
            var assembly = context.LoadFromStream(stream);
            var programType = assembly.GetTypes().FirstOrDefault(IsValidProgramType);
            if (programType is null)
            {
                context.Unload();
                return ProgramRunResult.Failure(
                    ["Program must declare a concrete class implementing IPlayerProgram with a public parameterless constructor."]);
            }

            var instance = (IPlayerProgram)Activator.CreateInstance(programType)!;
            return ProgramRunResult.Success(new LoadedProgramSession(context, instance));
        }
        catch (TargetInvocationException error)
        {
            context.Unload();
            return ProgramRunResult.Failure([$"Program failed to start: {error.InnerException!.Message}"]);
        }
    }

    private static bool IsValidProgramType(Type type) =>
        !type.IsAbstract
        && typeof(IPlayerProgram).IsAssignableFrom(type)
        && type.GetConstructor(Type.EmptyTypes) is not null;

    private static MetadataReference[] LoadReferences()
    {
        var trustedAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return trustedAssemblies
            .Append(typeof(Combat).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray();
    }

    private sealed class IsolatedProgramLoadContext() : AssemblyLoadContext(isCollectible: true);

    private sealed class LoadedProgramSession(IsolatedProgramLoadContext context, IPlayerProgram program)
        : IPlayerProgramHandle
    {
        public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) =>
            program.DecideOrders(playerId, snapshot);

        public void Dispose() => context.Unload();
    }
}
