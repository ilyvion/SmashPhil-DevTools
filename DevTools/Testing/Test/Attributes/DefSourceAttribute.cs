using System;
using System.Reflection;
using HarmonyLib;
using JetBrains.Annotations;

namespace DevTools.Testing;

/// <summary>
/// Provides matching defs as parameter values.
/// </summary>
[PublicAPI, MeansImplicitUse]
[AttributeUsage(AttributeTargets.Parameter)]
public class DefsSourceAttribute : Attribute
{
  /// <summary>
  /// Defines a parameter list for all defs matching the parameter Def type.
  /// </summary>
  /// <param name="packageIds">
  /// Restrict the defs to those from mods matching these package ids.
  /// </param>
  public DefsSourceAttribute(params string[] packageIds)
  {
    OnlyFromMods = packageIds;
  }

  /// <summary>
  /// Defines a filtered parameter list for all defs matching the parameter Def type.
  /// </summary>
  /// <param name="type">Declaring type of the filter function.</param>
  /// <param name="filterName">Name of the filter function.</param>
  /// <param name="packageIds">
  /// Restrict the defs to those from mods matching these package ids.
  /// </param>
  public DefsSourceAttribute(Type type, string filterName, params string[] packageIds)
  {
    OnlyFromMods = packageIds;
    HasFilter = true;
    FilterType = type;
    FilterName = filterName;
  }

  /// <summary>
  /// Package ids allowed to provide defs.
  /// </summary>
  internal string[] OnlyFromMods { get; }

  /// <summary>
  /// Whether the attribute names a method used to filter defs.
  /// </summary>
  internal bool HasFilter { get; }

  internal Type FilterType { get; }

  internal string FilterName { get; }

  /// <summary>
  /// Looks up the method used to filter defs. Returns null if it doesn't exist, and throws if its name is ambiguous.
  /// </summary>
  internal MethodInfo FindFilter()
  {
    return AccessTools.Method(FilterType, FilterName);
  }
}
