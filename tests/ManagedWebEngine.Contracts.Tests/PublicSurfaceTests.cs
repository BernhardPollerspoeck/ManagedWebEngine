using System.Reflection;

namespace ManagedWebEngine.Contracts.Tests;

/// <summary>No type of a third-party library appears in a public contract or implementation signature (design principle 2).</summary>
public sealed class PublicSurfaceTests
{
    // System.ComponentModel and System.Collections.ObjectModel: the DevTools core's observable models (INotifyPropertyChanged,
    // ObservableCollection), which Avalonia, WPF and WinForms bind to (#1262).
    private static readonly string[] AllowedNamespaces =
        ["System", "System.Collections.Generic", "System.Threading", "System.Threading.Tasks", "System.IO", "System.ComponentModel",
         "System.Collections.ObjectModel"];

    // The raw Skia host (#1261) exists to draw into the integration's SKCanvas: SkiaSharp is its purpose, nothing else may appear.
    private static readonly Dictionary<string, string[]> AllowedThirdPartyNamespaces = new()
    {
        ["ManagedWebEngine.Host.Skia"] = ["SkiaSharp"],
    };

    public static TheoryData<string> AssemblyNames() =>
        [.. ContractAssemblies.All.Concat(ContractAssemblies.Implementations).Select(a => a.GetName().Name!)];

    [Theory]
    [MemberData(nameof(AssemblyNames))]
    public void Public_signatures_use_only_own_and_allowed_bcl_types(string assemblyName)
    {
        var assembly = ContractAssemblies.All.Concat(ContractAssemblies.Implementations).Single(a => a.GetName().Name == assemblyName);
        var violations = new List<string>();
        var allowed = AllowedNamespaces.Concat(AllowedThirdPartyNamespaces.GetValueOrDefault(assemblyName) ?? []).ToArray();

        foreach (var type in assembly.GetExportedTypes())
        {
            Check(type.BaseType, $"{type} base type", violations, allowed);
            // Interfaces a BCL base type brings along (e.g. ISerializable of Exception) are not part of our choice.
            foreach (var implemented in type.GetInterfaces().Except(type.BaseType?.GetInterfaces() ?? []))
            {
                Check(implemented, $"{type} interface", violations, allowed);
            }

            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var member in type.GetMembers(flags))
            {
                switch (member)
                {
                    case FieldInfo field:
                        Check(field.FieldType, $"{type}.{field.Name}", violations, allowed);
                        break;
                    case PropertyInfo property:
                        Check(property.PropertyType, $"{type}.{property.Name}", violations, allowed);
                        break;
                    case MethodBase method:
                        if (method is MethodInfo info)
                        {
                            Check(info.ReturnType, $"{type}.{method.Name} return", violations, allowed);
                        }

                        foreach (var parameter in method.GetParameters())
                        {
                            Check(parameter.ParameterType, $"{type}.{method.Name}({parameter.Name})", violations, allowed);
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

    private static void Check(Type? type, string where, List<string> violations, string[] allowed)
    {
        if (type is null)
        {
            return;
        }

        if (type.HasElementType)
        {
            Check(type.GetElementType(), where, violations, allowed);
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
                Check(argument, where, violations, allowed);
            }
        }

        var ns = type.Namespace ?? string.Empty;
        if (!allowed.Contains(ns) && !ns.StartsWith("ManagedWebEngine", StringComparison.Ordinal))
        {
            violations.Add($"{where}: {type.FullName}");
        }
    }
}
