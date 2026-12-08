using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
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
        IReadOnlyList<string> staticMutableFields,
        IReadOnlyList<TypeUsage> typeUsages)
    {
        TypeUsages = typeUsages;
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

    /// <summary>
    /// Which of this assembly's types uses which referenced type, read from method bodies: every
    /// call, field access, <c>newobj</c>, and token load. Code in a nested type (a lambda's closure,
    /// an async state machine) counts as its outermost declaring type's, since that is where the
    /// author wrote it.
    /// </summary>
    public IReadOnlyList<TypeUsage> TypeUsages { get; }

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

        var usages = new HashSet<TypeUsage>();
        foreach (var typeHandle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(typeHandle);
            var user = FullName(md, Outermost(md, type));
            foreach (var methodHandle in type.GetMethods())
            {
                var method = md.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0)
                {
                    continue;
                }

                var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
                foreach (var token in ILTokens.Read(il))
                {
                    if (ReferencedTypeName(md, MetadataTokens.EntityHandle(token)) is { } referenced)
                    {
                        usages.Add(new TypeUsage(user, referenced));
                    }
                }
            }
        }

        return new AssemblyMetadata(assemblyName, assemblies, types, members, staticMutable, [.. usages]);
    }

    private static TypeDefinition Outermost(MetadataReader md, TypeDefinition type)
    {
        while (!type.GetDeclaringType().IsNil)
        {
            type = md.GetTypeDefinition(type.GetDeclaringType());
        }

        return type;
    }

    /// <summary>The type an IL token refers to, or whose member it refers to; <c>null</c> for anything else.</summary>
    private static string? ReferencedTypeName(MetadataReader md, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.TypeReference:
                return TypeName(md, (TypeReferenceHandle)handle);
            case HandleKind.TypeDefinition:
                return FullName(md, md.GetTypeDefinition((TypeDefinitionHandle)handle));
            case HandleKind.TypeSpecification:
                return GenericTypeName(md, (TypeSpecificationHandle)handle);
            case HandleKind.MemberReference:
                return ReferencedTypeName(md, md.GetMemberReference((MemberReferenceHandle)handle).Parent);
            case HandleKind.MethodSpecification:
                return ReferencedTypeName(md, md.GetMethodSpecification((MethodSpecificationHandle)handle).Method);
            case HandleKind.MethodDefinition:
                return FullName(md, md.GetTypeDefinition(md.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType()));
            case HandleKind.FieldDefinition:
                return FullName(md, md.GetTypeDefinition(md.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType()));
            default:
                return null;
        }
    }

    /// <summary>For <c>List&lt;T&gt;</c>-style instantiations, the generic type's name; <c>null</c> for arrays and the like.</summary>
    private static string? GenericTypeName(MetadataReader md, TypeSpecificationHandle handle)
    {
        var blob = md.GetBlobReader(md.GetTypeSpecification(handle).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
        {
            return null;
        }

        blob.ReadSignatureTypeCode(); // class or valuetype
        return ReferencedTypeName(md, blob.ReadTypeHandle());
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

/// <summary>Code in <paramref name="User"/> (a type in the inspected assembly) uses <paramref name="Used"/>.</summary>
internal readonly record struct TypeUsage(string User, string Used);

/// <summary>Walks a method body and yields the metadata token of every instruction that carries one.</summary>
internal static class ILTokens
{
    private static readonly Dictionary<short, OperandType> Operands =
        typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => (OpCode)f.GetValue(null)!)
            .ToDictionary(o => o.Value, o => o.OperandType);

    public static IEnumerable<int> Read(BlobReader il)
    {
        var tokens = new List<int>();
        while (il.RemainingBytes > 0)
        {
            short code = il.ReadByte();
            if (code == 0xFE)
            {
                code = (short)(0xFE00 | il.ReadByte());
            }

            switch (Operands[code])
            {
                case OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineType or OperandType.InlineTok:
                    tokens.Add(il.ReadInt32());
                    break;
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    il.Offset += 1;
                    break;
                case OperandType.InlineVar:
                    il.Offset += 2;
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    il.Offset += 8;
                    break;
                case OperandType.InlineSwitch:
                    // Read the count first: `Offset += 4 * ReadInt32()` would take Offset from
                    // before the count was read and land four bytes short.
                    var targets = il.ReadInt32();
                    il.Offset += 4 * targets;
                    break;
                default: // InlineI, InlineBrTarget, InlineSig, InlineString, ShortInlineR
                    il.Offset += 4;
                    break;
            }
        }

        return tokens;
    }
}
