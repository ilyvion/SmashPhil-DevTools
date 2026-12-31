using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using System.Threading;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Logging;
using Mono.Cecil;
using AssemblyName = System.Reflection.AssemblyName;
using TypeAttributes = System.Reflection.TypeAttributes;

namespace DevTools.TestAdapter;

[FileExtension(".dll")]
[DefaultExecutorUri(AdapterInfo.ExecutorUri)]
public sealed class TestDiscoverer : ITestDiscoverer
{
  private const string TestCaseFile = "LoadedTestCases-{0}.json";
  private const string ModsConfigFile = "ModsConfig.xml";
  private const string MutexName = "DevToolsDiscoverer";

  private readonly Mutex mutex = new(initiallyOwned: false, name: MutexName);

  void ITestDiscoverer.DiscoverTests(IEnumerable<string> sources,
    IDiscoveryContext discoveryContext, IMessageLogger logger, ITestCaseDiscoverySink discoverySink)
  {
    RunSettings settings = new(discoveryContext.RunSettings);

    foreach (string source in sources)
    {
      string sourceName = Path.GetFileNameWithoutExtension(source);
      TestData data = FetchTestData(sourceName, settings);
      if (data != null)
      {
        LoadFromData(data, discoverySink);
      }
      else
      {
        using DefaultAssemblyResolver resolver = new();
        // A mod's assemblies are usually next to its tests, and the game's are next to its executable
        resolver.AddSearchDirectory(Path.GetDirectoryName(source));
        resolver.AddSearchDirectory(Path.GetDirectoryName(settings.ExePath));
        using var assemblyDef = AssemblyDefinition.ReadAssembly(source,
          new ReaderParameters { AssemblyResolver = resolver });
        LoadFromDefinitions(source, assemblyDef, logger, discoverySink);
      }
    }
  }

  private TestData FetchTestData(string source, RunSettings settings)
  {
    string fileName = string.Format(TestCaseFile, source);
    TestData data;
    if (settings.AutoRecacheOnBuild)
    {
      using MutexLock mutexLock = new(mutex);
      data = DataLoader<TestData>.Load(fileName);
      if (data is null || OutOfDateCache(data))
      {
        QuickBootGame(settings);
        data = DataLoader<TestData>.Load(fileName);
      }
    }
    else
    {
      data = DataLoader<TestData>.Load(fileName);
    }
    return data;
  }

  private static bool OutOfDateCache(TestData data)
  {
    string modsConfigPath = Path.Combine(GameFilePaths.SaveDataFolderPath, ModsConfigFile);
    FileInfo file = new(modsConfigPath);
    if (file is not { Exists: true })
    {
      Console.Error.WriteLine($"Unable to find {ModsConfigFile} at {modsConfigPath}");
      return false;
    }

    string xml = File.ReadAllText(file.FullName);
    XElement root = XDocument.Parse(xml).Root;
    bool isStale = root == null;
    if (root != null)
    {
      string version = root.Element("version")?.Value;
      isStale = version != data.Version;
      List<string> mods = root.Element("activeMods")?.Elements("li").Select(node => node.Value).ToList();
      isStale |= mods is null || data.ModList is null || mods.Count != data.ModList.Length;
      if (!isStale && mods is { Count: > 0 })
      {
        isStale = !data.ModList.SequenceEqual(mods);
      }
    }
    return isStale;
  }

  private static void LoadFromDefinitions(string path, AssemblyDefinition def, IMessageLogger logger,
    ITestCaseDiscoverySink discoverySink)
  {
    foreach (TypeDefinition type in GetTypes(def.MainModule.Types))
    {
      if (!type.IsClass || type.IsAbstract || !HasAttribute(GetAttributes(type), DevToolTypes.TestFixture))
        continue;

      List<string> fixtureNames = GetFixtureNames(type, logger);
      if (fixtureNames.Count == 0)
        continue;

      foreach (MethodDefinition method in GetMethods(type, logger))
      {
        List<string> names = AddTestsFrom(method, logger).ToList();
        foreach (string fixtureName in fixtureNames)
        {
          foreach (string name in names)
          {
            string fullName = $"{fixtureName}.{name}";
            TestCase testCase = new(fullName, new Uri(AdapterInfo.ExecutorUri), path)
            {
              // The game selects tests by their full name
              DisplayName = fullName
            };
            discoverySink.SendTestCase(testCase);
          }
        }
      }
    }
  }

  private static void LoadFromData(TestData data, ITestCaseDiscoverySink discoverySink)
  {
    foreach (var metaData in data.Tests)
    {
      TestCase testCase = new(metaData.FullyQualifiedName, new Uri(AdapterInfo.ExecutorUri), metaData.Source)
      {
        DisplayName = metaData.FullName
      };
      discoverySink.SendTestCase(testCase);
    }
  }

  /// <returns>The names that the game gives the fixtures of a type, or none if it doesn't register the type.</returns>
  private static List<string> GetFixtureNames(TypeDefinition type, IMessageLogger logger)
  {
    List<string> names = [];
    List<MethodDefinition> constructors = type.Methods
      .Where(method => method is { IsConstructor: true, IsStatic: false, IsPublic: true }).ToList();
    if (constructors.Count != 1)
      return names;

    Dictionary<string, int> counts = [];
    foreach (string arguments in GetParameterTexts(constructors[0], logger))
    {
      string name = ReflectionName(type) + arguments;
      int count = counts[name] = counts.GetValueOrDefault(name) + 1;
      names.Add(count > 1 ? $"{name}#{count}" : name);
    }
    return names;
  }

  private static IEnumerable<string> AddTestsFrom(MethodDefinition method, IMessageLogger logger)
  {
    List<CustomAttribute> attributes = GetDeclarations(method).SelectMany(decl => decl.CustomAttributes).ToList();
    if (HasAttribute(attributes, DevToolTypes.Test))
    {
      foreach (string arguments in GetParameterTexts(method, logger))
      {
        yield return method.Name + arguments;
      }
    }
    else if (HasAttribute(attributes, DevToolTypes.TestCase))
    {
      foreach (CustomAttribute attribute in attributes)
      {
        if (attribute.AttributeType.FullName != DevToolTypes.TestCase)
          continue;

        if (GetArguments(attribute, method, logger) is { } args)
        {
          yield return method.Name + JoinArguments(args);
        }
      }
    }
  }

  /// <returns>
  /// The argument part of the name of each test or fixture that the game creates from a method or constructor. None if
  /// only the game knows the arguments.
  /// </returns>
  private static IEnumerable<string> GetParameterTexts(MethodDefinition method, IMessageLogger logger)
  {
    // The game passes no arguments when there are several parameters
    if (method.Parameters is not { Count: 1 })
      return [""];

    List<CustomAttribute> attributes =
      GetDeclarations(method).SelectMany(decl => decl.Parameters[0].CustomAttributes).ToList();
    if (attributes.Any(attr => attr.AttributeType.FullName is DevToolTypes.ParametersSource or DevToolTypes.DefsSource))
    {
      logger.SendMessage(TestMessageLevel.Warning,
        $"Tests of {ReflectionName(method.DeclaringType)}.{method.Name} are not listed, because only the game knows " +
        "their arguments. Listing them takes the test manifest that the game writes.");
      return [];
    }

    // The game logs an error for a parameter without a source, but registers the test without arguments
    if (attributes.Find(attr => attr.AttributeType.FullName == DevToolTypes.Parameters) is not { } attribute)
      return [""];

    if (GetArguments(attribute, method, logger) is not { } args)
      return [];

    return args.Length == 0 ? [""] : args.Select(arg => JoinArguments([arg]));
  }

  /// <returns>
  /// The formatted values of an attribute's params array, or null if it is null or can't be read.
  /// </returns>
  private static string[] GetArguments(CustomAttribute attribute, MethodDefinition method,
    IMessageLogger logger)
  {
    try
    {
      if (attribute.ConstructorArguments is { Count: > 0 } arguments)
      {
        if (arguments[0].Value is CustomAttributeArgument[] values)
          return values.Select(FormatArgument).ToArray();

        logger.SendMessage(TestMessageLevel.Warning,
          $"Tests of {ReflectionName(method.DeclaringType)}.{method.Name} are not listed, because the argument array " +
          $"of {attribute.AttributeType.Name} is null.");
        return null;
      }
    }
    catch (Exception ex) when (ex is AssemblyResolutionException or ResolutionException)
    {
      // Enums and open generic types take their definition, whose assembly doesn't have to be next to the tests
    }
    logger.SendMessage(TestMessageLevel.Warning,
      $"Tests of {ReflectionName(method.DeclaringType)}.{method.Name} are not listed, because the type of an argument " +
      $"in {attribute.AttributeType.Name} was not found.");
    return null;
  }

  /// <returns>
  /// The methods that reflection gives the game for a type. They include inherited ones that aren't private or static.
  /// </returns>
  private static List<MethodDefinition> GetMethods(TypeDefinition type, IMessageLogger logger)
  {
    List<MethodDefinition> methods = [.. type.Methods];
    TypeDefinition last = type;
    foreach (TypeDefinition baseType in GetBaseTypes(type))
    {
      methods.AddRange(baseType.Methods
        .Where(method => method is { IsPrivate: false, IsStatic: false, IsConstructor: false } &&
          !methods.Exists(other => Overrides(other, method))).ToList());
      last = baseType;
    }
    if (HasBaseType(last))
    {
      logger.SendMessage(TestMessageLevel.Warning,
        $"Tests that {ReflectionName(type)} inherits from {ReflectionName(last.BaseType)} are not listed, because " +
        "that type was not found.");
    }
    return methods;
  }

  /// <returns>The types that a type inherits from, up to the first one that can't be found.</returns>
  private static IEnumerable<TypeDefinition> GetBaseTypes(TypeDefinition type)
  {
    while (HasBaseType(type))
    {
      try
      {
        type = type.BaseType.Resolve();
      }
      catch (AssemblyResolutionException)
      {
        yield break;
      }
      if (type is null)
        yield break;

      yield return type;
    }
  }

  private static bool HasBaseType(TypeDefinition type)
  {
    return type.BaseType is { FullName: not "System.Object" };
  }

  private static bool Overrides(MethodDefinition method, MethodDefinition baseMethod)
  {
    return method is { IsVirtual: true, IsNewSlot: false } && baseMethod.IsVirtual &&
      method.Name == baseMethod.Name && method.Parameters.Count == baseMethod.Parameters.Count &&
      method.Parameters.Zip(baseMethod.Parameters).All(pair =>
        pair.Second.ParameterType.ContainsGenericParameter ||
        pair.First.ParameterType.FullName == pair.Second.ParameterType.FullName);
  }

  /// <returns>A method and those that it overrides, whose attributes it inherits.</returns>
  private static IEnumerable<MethodDefinition> GetDeclarations(MethodDefinition method)
  {
    return GetBaseTypes(method.DeclaringType).SelectMany(type => type.Methods)
      .Where(baseMethod => Overrides(method, baseMethod)).Prepend(method);
  }

  private static IEnumerable<CustomAttribute> GetAttributes(TypeDefinition type)
  {
    return GetBaseTypes(type).Prepend(type).SelectMany(decl => decl.CustomAttributes);
  }

  private static bool HasAttribute(IEnumerable<CustomAttribute> attributes, string attribute)
  {
    bool matches = false;
    foreach (CustomAttribute attr in attributes)
    {
      string fullName = attr.AttributeType.FullName;
      if (fullName == DevToolTypes.Disabled)
        return false;

      matches |= fullName == attribute;
    }
    return matches;
  }

  private static IEnumerable<TypeDefinition> GetTypes(IEnumerable<TypeDefinition> types)
  {
    foreach (TypeDefinition type in types)
    {
      yield return type;

      foreach (TypeDefinition nested in GetTypes(type.NestedTypes))
      {
        yield return nested;
      }
    }
  }

  private static string JoinArguments(string[] arguments)
  {
    return arguments.Length == 0 ? "" : $"({string.Join(",", arguments)})";
  }

  /// <summary>
  /// Formats an argument as the game does, with its ToString.
  /// </summary>
  private static string FormatArgument(CustomAttributeArgument argument)
  {
    object value = argument.Value;

    // Cecil wraps boxed object arguments.
    if (value is CustomAttributeArgument boxed)
      return FormatArgument(boxed);

    if (value is CustomAttributeArgument[])
      return FormatType(argument.Type);

    if (value is TypeReference type)
      return FormatType(type);

    // Cecil gives an enum's value as a number
    if (value is ValueType && !argument.Type.IsPrimitive)
      return FormatEnum(argument.Type.Resolve(), value);

    return Convert.ToString(value, CultureInfo.InvariantCulture);
  }

  /// <summary>
  /// Formats an enum's value with a copy of the enum, since its assembly can't be loaded without the game.
  /// </summary>
  private static string FormatEnum(TypeDefinition type, object value)
  {
    EnumBuilder builder = AssemblyBuilder
      .DefineDynamicAssembly(new AssemblyName("Enums"), AssemblyBuilderAccess.RunAndCollect)
      .DefineDynamicModule("Enums")
      .DefineEnum(type.Name, TypeAttributes.Public, value.GetType());
    foreach (FieldDefinition field in type.Fields.Where(field => field.HasConstant))
    {
      builder.DefineLiteral(field.Name, field.Constant);
    }
    if (type.CustomAttributes.Any(attr => attr.AttributeType.FullName == typeof(FlagsAttribute).FullName))
    {
      builder.SetCustomAttribute(
        new CustomAttributeBuilder(typeof(FlagsAttribute).GetConstructor(Type.EmptyTypes)!, []));
    }
    return Enum.ToObject(builder.CreateType(), value).ToString();
  }

  /// <summary>
  /// Formats a type as reflection's ToString does, with its type arguments or, without any, its type parameters.
  /// </summary>
  private static string FormatType(TypeReference type)
  {
    switch (type)
    {
      case ArrayType array:
        return $"{FormatType(array.ElementType)}[{new string(',', array.Rank - 1)}]";
      case GenericInstanceType generic:
        IEnumerable<string> arguments = generic.GenericArguments.Select(FormatType);
        return $"{ReflectionName(generic.ElementType)}[{string.Join(",", arguments)}]";
    }

    string name = ReflectionName(type);
    if (type is TypeSpecification || !name.Contains('`'))
      return name;

    TypeDefinition definition = type.Resolve() ?? throw new ResolutionException(type);
    return $"{name}[{string.Join(",", definition.GenericParameters.Select(parameter => parameter.Name))}]";
  }

  private static string ReflectionName(TypeReference type)
  {
    // Cecil uses "/" for nested types, reflection uses "+"
    return type.FullName.Replace('/', '+');
  }

  private static void QuickBootGame(RunSettings settings)
  {
    ProcessStartInfo startInfo = new()
    {
      FileName = settings.ExePath,
      WorkingDirectory = Path.GetDirectoryName(settings.ExePath)!,
      UseShellExecute = true,
      CreateNoWindow = false,
      WindowStyle = ProcessWindowStyle.Normal
    };
    startInfo.ArgumentList.Add($"--test-discovery={settings.PackageId}");
    startInfo.ArgumentList.Add("-QuitAfterBoot");
    startInfo.ArgumentList.Add("-Headless");
    using Process process = Process.Start(startInfo);
    process?.WaitForExit();
  }
}
