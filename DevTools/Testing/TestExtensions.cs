using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using JetBrains.Annotations;
using UnityEngine.Assertions;
using Verse;

namespace DevTools.Testing;

[PublicAPI]
public static class TestExtensions
{
  public static bool HasParameterSource(ParameterInfo pinfo)
  {
    return pinfo.GetCustomAttribute<ParametersSourceAttribute>() != null ||
           pinfo.GetCustomAttribute<ParametersAttribute>() != null ||
           pinfo.GetCustomAttribute<DefsSourceAttribute>() != null;
  }

  public static object CreateTestClass(this ITestFixture fixture)
  {
    return fixture.Args.Length == 0 ?
      Activator.CreateInstance(fixture.Type) :
      Activator.CreateInstance(fixture.Type, fixture.Args);
  }

  public static bool IsSubRoutine(this ITestFunction function)
  {
    return function.MethodInfo.ReturnType == typeof(IEnumerator);
  }

  public static void AddTestMethods<T>(this ITestFixture fixture, MethodInfo methodInfo, MethodType methodType,
    List<ITestFunction> methodList) where T : Attribute
  {
    if (methodInfo.TryGetAttribute<T>() is null)
      return;

    if (!MethodIsSafe(methodInfo, out string reason))
    {
      Log.Error($"Unable to add {methodInfo.Name} to fixture. {reason}");
      return;
    }

    if (methodInfo.MissingRequiredMods() || methodInfo.HasDisallowedMods())
      return;

    TestGenerator generator = new(fixture, methodInfo, methodType);
    methodList.AddRange(generator.GenerateAll());
    return;

    static bool MethodIsSafe(MethodInfo method, out string reason)
    {
      reason = null;
      if (method.ReturnType != typeof(void))
      {
        if (method.HasAttribute<SetUpAttribute>() || method.HasAttribute<TearDownAttribute>() ||
            method.HasAttribute<OneTimeSetUpAttribute>() || method.HasAttribute<OneTimeTearDownAttribute>())
        {
          reason = "Return type must be void.";
          return false;
        }
      }
      return true;
    }
  }

  public static bool MissingRequiredMods(this ITestCase testCase)
  {
    if (testCase.MetaData.Get<string[]>(MetaDataName.LoadIfAllModsActive) is { } packageIdsAll &&
        !ModLister.AllModsActiveNoSuffix(packageIdsAll))
    {
      return true;
    }
    return testCase.MetaData.Get<string[]>(MetaDataName.LoadIfAnyModsActive) is { } packageIdsAny &&
           !ModLister.AnyModActiveNoSuffix(packageIdsAny);
  }

  public static bool MissingRequiredMods(this MemberInfo memberInfo)
  {
    if (memberInfo.TryGetAttribute<LoadIfModsActiveAttribute>() is { } loadIfModsActive &&
        !ModLister.AllModsActiveNoSuffix(loadIfModsActive.PackageIds))
    {
      return true;
    }
    return memberInfo.TryGetAttribute<LoadIfAnyModsActiveAttribute>() is { } loadIfAnyModActive &&
           !ModLister.AnyModActiveNoSuffix(loadIfAnyModActive.PackageIds);
  }

  public static bool HasDisallowedMods(this MemberInfo memberInfo)
  {
    return memberInfo.TryGetAttribute<LoadIfModsInactiveAttribute>() is { } loadIfModsInactive &&
           ModLister.AnyModActiveNoSuffix(loadIfModsInactive.PackageIds);
  }

  /// <returns>
  /// The arguments of each test or fixture to register for a method or constructor. Empty to register one without
  /// arguments, or null to register none.
  /// </returns>
  public static List<object[]> ExtractParameters(MethodBase method)
  {
    ParameterInfo[] parameters = method.GetParameters();
    if (parameters.Length == 0)
      return [];

    if (parameters.Length > 0 && !parameters.All(HasParameterSource))
    {
      Log.Error("Tests do not support parameters with no source attribute");
      return [];
    }

    if (parameters.Length > 1)
    {
      Log.Error("Multiple parameters with source attributes is not yet supported.");
      return [];
    }

    Type type = method.DeclaringType;
    Assert.IsNotNull(type);
    ParameterInfo pinfo = parameters[0];
    List<object[]> args = [];
    if (pinfo.GetCustomAttribute<ParametersSourceAttribute>() is { } sourceAttr)
    {
      if (!TryAddArgs(() => AddArgsFromParamSource(sourceAttr.Type ?? type, sourceAttr.Name)))
        return null;
    }
    else if (pinfo.GetCustomAttribute<ParametersAttribute>() is { } paramsAttr)
    {
      if (paramsAttr.Arguments == null)
      {
        Log.Error($"Unable to register {type.Name}.{method.Name}. The argument array of its Parameters attribute " +
          "is null.");
        return null;
      }
      foreach (object obj in paramsAttr.Arguments)
      {
        args.Add([obj]);
      }
    }
    else if (pinfo.GetCustomAttribute<DefsSourceAttribute>() is { } defParamAttr)
    {
      if (!TryAddArgs(() => AddArgsFromDefParameter(defParamAttr)))
        return null;
    }
    else
    {
      Log.Error($"Unable to register test fixture {type.Name}. MethodBase has parameters with no input attribute.");
    }
    return args;

    // An exception that leaves this method would keep the fixture's remaining methods from being registered.
    bool TryAddArgs(Action addArgs)
    {
      try
      {
        addArgs();
        return true;
      }
      catch (Exception ex)
      {
        Log.Error($"Unable to register {type.Name}.{method.Name}. The source of its parameter threw an " +
          $"exception.\n{ex}");
        return false;
      }
    }

    void AddArgsFromDefParameter(DefsSourceAttribute attribute)
    {
      MethodInfo filter = null;
      if (attribute.HasFilter)
      {
        filter = attribute.FindFilter();
        if (filter == null)
        {
          Log.Error($"Unable to register {type.Name}.{method.Name}. The filter that its DefsSource attribute names, " +
            $"{attribute.FilterType}::{attribute.FilterName}, was not found.");
          args = null;
          return;
        }
      }
      HashSet<string> allowedPackageIds = !attribute.OnlyFromMods.NullOrEmpty() ?
          attribute.OnlyFromMods.ToHashSet() :
          null;
      var defs = GenDefDatabase.GetAllDefsInDatabaseForDef(pinfo.ParameterType);
      foreach (Def def in defs)
      {
        // Defs with no mod assigned are runtime defs that were incorrectly added, or mock defs.
        if (def.modContentPack is null)
          continue;
        // Invoked via reflection, the return value could be null or mistyped. Better to let the exception throw than
        // fail this check silently.
        if (filter != null && !(bool)filter.Invoke(null, [def])!)
          continue;

        if (allowedPackageIds == null ||
            allowedPackageIds.Contains(def.modContentPack.PackageIdPlayerFacing.ToLowerInvariant()))
        {
          args.Add([def]);
        }
      }
    }

    void AddArgsFromParamSource(Type sourceType, string sourceName)
    {
      if (sourceName.NullOrEmpty())
      {
        Log.Error($"Unable to register {type.Name}.{method.Name}. The name in its ParametersSource attribute is empty.");
        args = null;
        return;
      }
      // Try field first, then fall back to iterator function
      FieldInfo sourceField = AccessTools.Field(sourceType, sourceName);
      if (sourceField != null)
      {
        Array paramArray = (Array)sourceField.GetValue(null);
        foreach (object obj in paramArray)
        {
          args.Add([obj]);
        }
        return;
      }
      MethodInfo sourceMethod = AccessTools.Method(sourceType, sourceName);
      if (sourceMethod == null)
      {
        Log.Error($"Unable to register {type.Name}.{method.Name}. The member that its ParametersSource attribute " +
          $"names, {sourceType}::{sourceName}, was not found.");
        args = null;
        return;
      }
      IEnumerable objects = (IEnumerable)sourceMethod.Invoke(null, []);
      foreach (object obj in objects)
      {
        args.Add([obj]);
      }
    }
  }

  public static IEnumerable<T> CreateAllFixtures<T>(Func<T> factory, MemberInfo memberInfo, ConstructorInfo ctor)
    where T : ITestFixture
  {
    List<object[]> args = ExtractParameters(ctor);
    if (args == null)
      yield break;

    if (args.Count == 0)
    {
      T fixture = factory();
      fixture.MetaData.Load(memberInfo);
      if (!fixture.MetaData.Get<bool>(MetaDataName.Disabled))
      {
        fixture.Args = [];
        yield return fixture;
      }
      yield break;
    }

    foreach (object[] arg in args)
    {
      T fixture = factory();
      fixture.MetaData.Load(memberInfo);
      if (fixture.MetaData.Get<bool>(MetaDataName.Disabled))
        continue;

      fixture.Args = [.. arg];
      yield return fixture;
    }
  }
}