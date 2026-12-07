using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace Inu.Architecture.Tests;

/// <summary>
/// What a compiled assembly depends on, read from its metadata without loading it.
/// Reading IL references (rather than source text) catches usages however they are spelled:
/// <c>Console.Write</c>, <c>System.Console.Out</c>, <c>using static System.Console</c>.
/// </summary>
internal sealed class AssemblyMetadata
{
    private AssemblyMetadata(
        string name,
        IReadOnlyList<string> assemblyReferences,
        IReadOnlyList<string> typeReferences,
        IReadOnlyList<string> memberReferences,
        IReadOnlyList<string> staticMutableFields)
    {
        Name = name;
        AssemblyReferences = assemblyReferences;
        TypeReferences = typeReferences;
        MemberReferences = memberReferences;
        StaticMutableFields = staticMutableFields;
    }

    public string Name { get; }

    /// <summary>Simple names of referenced assemblies, e.g. <c>System.Runtime</c>.</summary>
    public IReadOnlyList<string> AssemblyReferences { get; }

    /// <summary>Full names of referenced types, e.g. <c>System.Console</c>.</summary>
    public IReadOnlyList<string> TypeReferences { get; }

    /// <summary>Referenced members as <c>Type::Member</c>, e.g. <c>System.DateTime::get_Now</c>.</summary>
    public IReadOnlyList<string> MemberReferences { get; }

    /// <summary>Static fields that are neither readonly nor const, as <c>Type::field</c>.</summary>
    public IReadOnlyList<string> StaticMutableFields { get; }

    /// <summary>Simple names of every assembly in the shared .NET runtime this test runs on.</summary>
    public static IReadOnlySet<string> FrameworkAssemblyNames { get; } =
        Directory.EnumerateFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Finds <paramref name="assemblyName"/>.dll beside the tests, or in its own folder under
    /// modules/ for the two front ends, whose file names differ only in case (see the csproj).
    /// The match is exact, so asking for <c>inu</c> can never read <c>INU</c>.
    /// </summary>
    private static string Locate(string assemblyName)
    {
        var fileName = assemblyName + ".dll";
        var candidates = new[] { AppContext.BaseDirectory }
            .Concat(Directory.Exists(Path.Combine(AppContext.BaseDirectory, "modules"))
                ? Directory.EnumerateDirectories(Path.Combine(AppContext.BaseDirectory, "modules"))
                : [])
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.dll"))
            .Where(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.Ordinal))
            .ToList();

        Assert.True(candidates.Count == 1, $"Expected exactly one {fileName} beside the tests or under modules/; found {candidates.Count}.");
        return candidates[0];
    }

    public static AssemblyMetadata Load(string assemblyName)
    {
        var path = Locate(assemblyName);

        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();

        var assemblies = md.AssemblyReferences
            .Select(h => md.GetString(md.GetAssemblyReference(h).Name))
            .ToList();

        var types = md.TypeReferences
            .Select(h => TypeName(md, h))
            .ToList();

        var members = new List<string>();
        foreach (var handle in md.MemberReferences)
        {
            var member = md.GetMemberReference(handle);
            if (member.Parent.Kind == HandleKind.TypeReference)
            {
                members.Add($"{TypeName(md, (TypeReferenceHandle)member.Parent)}::{md.GetString(member.Name)}");
            }
        }

        var staticMutable = new List<string>();
        foreach (var typeHandle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(typeHandle);
            // Compiler-generated types (lambda caches in <>c, closures, async and iterator
            // state machines) hold no state the author wrote, so they are not the author's
            // static mutable state. Auto-property backing fields live in the declaring type
            // and are still checked, so `static int Count { get; set; }` is caught.
            if (IsCompilerGenerated(md, type))
            {
                continue;
            }

            foreach (var fieldHandle in type.GetFields())
            {
                var field = md.GetFieldDefinition(fieldHandle);
                var attributes = field.Attributes;
                if ((attributes & FieldAttributes.Static) != 0
                    && (attributes & (FieldAttributes.InitOnly | FieldAttributes.Literal)) == 0)
                {
                    staticMutable.Add($"{FullName(md, type)}::{md.GetString(field.Name)}");
                }
            }
        }

        return new AssemblyMetadata(assemblyName, assemblies, types, members, staticMutable);
    }

    private static bool IsCompilerGenerated(MetadataReader md, TypeDefinition type)
    {
        // Walk out through nesting: a closure nested in a compiler-generated type counts too.
        var current = type;
        while (true)
        {
            if (md.GetString(current.Name).StartsWith('<'))
            {
                return true;
            }

            var declaring = current.GetDeclaringType();
            if (declaring.IsNil)
            {
                return false;
            }

            current = md.GetTypeDefinition(declaring);
        }
    }

    private static string FullName(MetadataReader md, TypeDefinition type)
    {
        var declaring = type.GetDeclaringType();
        if (!declaring.IsNil)
        {
            return $"{FullName(md, md.GetTypeDefinition(declaring))}+{md.GetString(type.Name)}";
        }

        var ns = md.GetString(type.Namespace);
        return ns.Length == 0 ? md.GetString(type.Name) : $"{ns}.{md.GetString(type.Name)}";
    }

    private static string TypeName(MetadataReader md, TypeReferenceHandle handle)
    {
        var type = md.GetTypeReference(handle);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
        {
            return $"{TypeName(md, (TypeReferenceHandle)type.ResolutionScope)}+{md.GetString(type.Name)}";
        }

        var ns = md.GetString(type.Namespace);
        return ns.Length == 0 ? md.GetString(type.Name) : $"{ns}.{md.GetString(type.Name)}";
    }
}
