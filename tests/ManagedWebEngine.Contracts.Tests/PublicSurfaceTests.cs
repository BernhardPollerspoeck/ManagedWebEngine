using System.Reflection;

namespace ManagedWebEngine.Contracts.Tests;

/// <summary>No type of a third-party library appears in a public contract or implementation signature (design principle 2).</summary>
public sealed class PublicSurfaceTests
{
    private static readonly string[] AllowedNamespaces =
        ["System", "System.Collections.Generic", "System.Threading", "System.Threading.Tasks", "System.IO"];

    private static readonly System.Reflection.Assembly[] Checked = [.. ContractAssemblies.All, .. ContractAssemblies.Implementations];

    public static TheoryData<string> AssemblyNames() => [.. Checked.Select(a => a.GetName().Name!)];

    [Theory]
    [MemberData(nameof(AssemblyNames))]
    public void Public_signatures_use_only_own_and_allowed_bcl_types(string assemblyName)
    {
        var assembly = Checked.Single(a => a.GetName().Name == assemblyName);
        var violations = new List<string>();

        foreach (var type in assembly.GetExportedTypes())
        {
            Check(type.BaseType, $"{type} base type", violations);
            // Interfaces a BCL base type brings along (e.g. ISerializable of Exception) are not part of our choice.
            foreach (var implemented in type.GetInterfaces().Except(type.BaseType?.GetInterfaces() ?? []))
            {
                Check(implemented, $"{type} interface", violations);
            }

            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var member in type.GetMembers(flags))
            {
                switch (member)
                {
                    case FieldInfo field:
                        Check(field.FieldType, $"{type}.{field.Name}", violations);
                        break;
                    case PropertyInfo property:
                        Check(property.PropertyType, $"{type}.{property.Name}", violations);
                        break;
                    case MethodBase method:
                        if (method is MethodInfo info)
                        {
                            Check(info.ReturnType, $"{type}.{method.Name} return", violations);
                        }

                        foreach (var parameter in method.GetParameters())
                        {
                            Check(parameter.ParameterType, $"{type}.{method.Name}({parameter.Name})", violations);
                        }

                        break;
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Host_abstractions_reference_nothing_but_the_runtime()
    {
        var references = typeof(ManagedWebEngine.Host.IEngineConnection).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.All(references, name => Assert.True(name == "netstandard" || name.StartsWith("System", StringComparison.Ordinal), name));
    }

    private static void Check(Type? type, string where, List<string> violations)
    {
        if (type is null)
        {
            return;
        }

        if (type.HasElementType)
        {
            Check(type.GetElementType(), where, violations);
            return;
        }

        if (type.IsGenericParameter)
        {
            return;
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                Check(argument, where, violations);
            }
        }

        var ns = type.Namespace ?? string.Empty;
        if (!AllowedNamespaces.Contains(ns) && !ns.StartsWith("ManagedWebEngine", StringComparison.Ordinal))
        {
            violations.Add($"{where}: {type.FullName}");
        }
    }
}
