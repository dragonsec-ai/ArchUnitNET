namespace ArchUnitSharp.Extraction;

using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

/// <summary>
/// A lightweight, read-only evaluation of one <c>.csproj</c>: enough of MSBuild to know what the
/// project compiles against and which global usings and preprocessor symbols its build defines,
/// without running MSBuild. Reads the project file, the nearest <c>Directory.Build.props</c> and
/// <c>Directory.Build.targets</c>, and the files they import.
/// </summary>
/// <remarks>
/// <para>
/// The evaluation follows MSBuild's two passes: properties in document order (imports expanded where
/// they appear, conditions evaluated against the properties defined so far), then items with every
/// property final. Conditions support the comparison operators, <c>and</c>/<c>or</c>/<c>!</c>,
/// parentheses, <c>Exists</c> and <c>HasTrailingSlash</c>; property expansion supports
/// <c>$(Name)</c>, the common string methods on a property (<c>$(Name.StartsWith('x'))</c>) and the
/// common <c>[MSBuild]</c>, <c>[System.IO.Path]</c> and <c>[System.String]</c> functions. A
/// condition this subset cannot evaluate counts as false and an unknown function expands to the
/// empty string: an approximation of one Debug build, which is what the graph describes.
/// </para>
/// <para>
/// The SDK's own targets are not read; the defaults that matter for binding are applied by hand:
/// the <c>TRACE</c> and configuration symbols, the target framework's symbols, the default
/// <c>obj/</c> folder and <c>EnableDefaultCompileItems</c>. A project that targets several
/// frameworks is evaluated a second time with the framework <see cref="TargetFramework.Choose"/>
/// picks as a global property, the way MSBuild's inner build sees it. This type is stateless and
/// safe for concurrent use.
/// </para>
/// </remarks>
internal static class MsBuildEvaluator
{
    /// <summary>The configuration the evaluation assumes: the one <c>dotnet build</c> and <c>dotnet test</c> use by default.</summary>
    public const string Configuration = "Debug";

    /// <summary>
    /// Evaluates the project file at <paramref name="projectFile"/>, or returns <see langword="null"/>
    /// with a diagnostic when it cannot be read as XML.
    /// </summary>
    /// <param name="projectFile">The project file's absolute path.</param>
    /// <param name="diagnostics">Receives a sentence per problem that makes the evaluation incomplete.</param>
    /// <returns>The evaluated project, or <see langword="null"/> when the file is not a readable project.</returns>
    public static MsBuildProject? Evaluate(string projectFile, ICollection<string> diagnostics)
    {
        string fullPath = PathNormaliser.Normalise(Path.GetFullPath(projectFile));
        XDocument? document = Load(fullPath, out string? error);
        if (document is null)
        {
            diagnostics.Add($"The project file '{fullPath}' could not be read ({error}); its files are bound without its references.");
            return null;
        }

        Evaluation evaluation = new Evaluation(fullPath, globalTargetFramework: null).Run(document);
        string targetFramework = evaluation.Property("TargetFramework");
        string targetFrameworks = evaluation.Property("TargetFrameworks");
        if (targetFramework.Length == 0 && targetFrameworks.Length > 0)
        {
            string[] monikers = SplitList(targetFrameworks);
            TargetFramework? chosen = TargetFramework.Choose(monikers);
            string? moniker = chosen is null
                ? null
                : monikers.FirstOrDefault(candidate => TargetFramework.Parse(candidate) == chosen);
            if (moniker is not null)
            {
                evaluation = new Evaluation(fullPath, moniker).Run(document);
            }
        }

        MsBuildProject project = evaluation.ToProject();
        foreach (string diagnostic in project.Diagnostics)
        {
            diagnostics.Add(diagnostic);
        }

        return project;
    }

    /// <summary>Splits an MSBuild list (<c>a;b; c</c>) into its non-empty, trimmed entries.</summary>
    internal static string[] SplitList(string value) =>
        value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static XDocument? Load(string path, out string? error)
    {
        try
        {
            error = null;
            return XDocument.Load(path, LoadOptions.None);
        }
        catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException)
        {
            error = exception.Message;
            return null;
        }
    }

    /// <summary>
    /// One evaluation run: the property table, the item groups collected for the item pass, and the
    /// file whose <c>MSBuildThisFile*</c> properties are current.
    /// </summary>
    private sealed class Evaluation
    {
        private readonly Dictionary<string, string> _properties = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _globalProperties = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(XElement Group, string File)> _itemGroups = new();
        private readonly HashSet<string> _imported = new(PathComparer.Instance);
        private readonly List<string> _diagnostics = new();
        private readonly string _projectFile;
        private readonly string _projectDirectory;
        private string _currentFile;
        private string _sdk = string.Empty;

        public Evaluation(string projectFile, string? globalTargetFramework)
        {
            _projectFile = projectFile;
            _projectDirectory = PathNormaliser.Normalise(Path.GetDirectoryName(projectFile)!);
            _currentFile = projectFile;

            Set("MSBuildProjectFullPath", projectFile);
            Set("MSBuildProjectDirectory", _projectDirectory);
            Set("MSBuildProjectFile", Path.GetFileName(projectFile));
            Set("MSBuildProjectName", Path.GetFileNameWithoutExtension(projectFile));
            Set("MSBuildProjectExtension", Path.GetExtension(projectFile));
            Set("Configuration", Configuration);
            Set("Platform", "AnyCPU");
            Set("Language", "C#");
            Set("MSBuildRuntimeType", "Core");
            Set("OS", OperatingSystem.IsWindows() ? "Windows_NT" : "Unix");

            if (globalTargetFramework is not null)
            {
                Set("TargetFramework", globalTargetFramework);
                _globalProperties.Add("TargetFramework");
            }
        }

        public string Property(string name) => _properties.TryGetValue(name, out string? value) ? value : string.Empty;

        public Evaluation Run(XDocument document)
        {
            XElement root = document.Root!;
            _sdk = ReadSdk(root);
            _imported.Add(_projectFile);

            ImportNearest("Directory.Build.props");
            ApplySdkPropsDefaults();
            WalkProperties(root, _projectFile);
            ApplySdkTargetsDefaults();
            ImportNearest("Directory.Build.targets");
            return this;
        }

        public MsBuildProject ToProject()
        {
            TargetFramework? framework = TargetFramework.Parse(Property("TargetFramework"));
            if (framework is null && Property("TargetFrameworkVersion") is { Length: > 1 } legacy)
            {
                framework = TargetFramework.Parse("net" + legacy.TrimStart('v', 'V').Replace(".", string.Empty, StringComparison.Ordinal));
            }

            if (framework is null)
            {
                _diagnostics.Add(
                    $"The project '{_projectFile}' names no target framework this library understands; it is bound against the running .NET's framework.");
            }

            var usings = new List<GlobalUsing>();
            if (IsTrue(Property("ImplicitUsings")) || Property("ImplicitUsings").Equals("enable", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string name in ImplicitUsings.For(_sdk, framework, IsTrue(Property("UseWindowsForms"))))
                {
                    usings.Add(new GlobalUsing(name, Alias: null, IsStatic: false));
                }
            }

            var projectReferences = new List<string>();
            var frameworkReferences = new List<string>(ImplicitUsings.SdkFrameworkReferences(_sdk));
            if (IsTrue(Property("UseWPF")) || IsTrue(Property("UseWindowsForms")))
            {
                frameworkReferences.Add("Microsoft.WindowsDesktop.App");
            }

            var assemblies = new List<string>();
            var compileIncludes = new List<string>();
            var compileGlobs = new List<string>();
            var compileRemoves = new List<string>();
            bool hasPackages = false;

            foreach ((XElement group, string file) in _itemGroups)
            {
                _currentFile = file;
                SetThisFile(file);
                if (!Condition(group))
                {
                    continue;
                }

                foreach (XElement item in group.Elements())
                {
                    if (!Condition(item))
                    {
                        continue;
                    }

                    string include = Expand(Attribute(item, "Include"));
                    string remove = Expand(Attribute(item, "Remove"));
                    switch (item.Name.LocalName)
                    {
                        case "Using":
                            ApplyUsing(usings, item, include, remove);
                            break;
                        case "ProjectReference":
                            ApplyProjectReference(projectReferences, item, include, remove);
                            break;
                        case "FrameworkReference":
                            frameworkReferences.AddRange(SplitList(include));
                            foreach (string removed in SplitList(remove))
                            {
                                frameworkReferences.RemoveAll(name => name.Equals(removed, StringComparison.OrdinalIgnoreCase));
                            }

                            break;
                        case "PackageReference":
                            hasPackages |= include.Length > 0;
                            break;
                        case "Reference":
                            string hintPath = Expand(Metadata(item, "HintPath"));
                            if (hintPath.Length > 0 && ResolvePath(hintPath, _projectDirectory) is { } resolved && File.Exists(resolved))
                            {
                                assemblies.Add(resolved);
                            }

                            break;
                        case "Compile":
                            foreach (string entry in SplitList(remove))
                            {
                                if (ResolvePath(entry, _projectDirectory) is { } removedPath)
                                {
                                    compileRemoves.Add(removedPath);
                                }
                            }

                            foreach (string entry in SplitList(include))
                            {
                                string? path = ResolvePath(entry, _projectDirectory);
                                if (path is null)
                                {
                                    continue;
                                }

                                if (entry.IndexOfAny(new[] { '*', '?' }) >= 0)
                                {
                                    compileGlobs.Add(path);
                                }
                                else
                                {
                                    compileIncludes.Add(path);
                                }
                            }

                            break;
                    }
                }
            }

            var symbols = new List<string>();
            foreach (string symbol in Property("DefineConstants").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (IsIdentifier(symbol) && !symbols.Contains(symbol, StringComparer.Ordinal))
                {
                    symbols.Add(symbol);
                }
            }

            if (framework is not null && !IsTrue(Property("DisableImplicitFrameworkDefines")))
            {
                foreach (string symbol in framework.PreprocessorSymbols())
                {
                    if (!symbols.Contains(symbol, StringComparer.Ordinal))
                    {
                        symbols.Add(symbol);
                    }
                }
            }

            string extensionsPath = Property("MSBuildProjectExtensionsPath");
            string assetsDirectory = ResolvePath(extensionsPath.Length > 0 ? extensionsPath : "obj/", _projectDirectory)
                ?? PathNormaliser.Normalise(Path.Combine(_projectDirectory, "obj"));
            string assemblyName = Property("AssemblyName");

            return new MsBuildProject
            {
                ProjectFile = _projectFile,
                Directory = _projectDirectory,
                AssemblyName = assemblyName.Length > 0 ? assemblyName : Path.GetFileNameWithoutExtension(_projectFile),
                Sdk = _sdk,
                TargetFramework = framework,
                Usings = usings.ToArray(),
                ProjectReferences = projectReferences.Distinct(PathComparer.Instance).ToArray(),
                FrameworkReferences = frameworkReferences.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                HasPackageReferences = hasPackages,
                AssemblyReferences = assemblies.Distinct(PathComparer.Instance).ToArray(),
                CompileIncludes = compileIncludes.Distinct(PathComparer.Instance).ToArray(),
                CompileIncludeGlobs = compileGlobs.Distinct(PathComparer.Instance).ToArray(),
                CompileRemoves = compileRemoves.Distinct(PathComparer.Instance).ToArray(),
                EnableDefaultCompileItems = _sdk.Length > 0 && !IsFalse(Property("EnableDefaultCompileItems")),
                PreprocessorSymbols = symbols.ToArray(),
                AssetsFile = PathNormaliser.Normalise(Path.Combine(assetsDirectory, "project.assets.json")),
                Diagnostics = _diagnostics.ToArray(),
            };
        }

        private void ApplyUsing(List<GlobalUsing> usings, XElement item, string include, string remove)
        {
            foreach (string removed in SplitList(remove))
            {
                usings.RemoveAll(entry => entry.Name.Equals(removed, StringComparison.OrdinalIgnoreCase));
            }

            string alias = Expand(Metadata(item, "Alias"));
            bool isStatic = IsTrue(Expand(Metadata(item, "Static")));
            foreach (string name in SplitList(include))
            {
                var entry = new GlobalUsing(name, alias.Length > 0 ? alias : null, isStatic);
                if (!usings.Contains(entry))
                {
                    usings.Add(entry);
                }
            }
        }

        private void ApplyProjectReference(List<string> references, XElement item, string include, string remove)
        {
            foreach (string removed in SplitList(remove))
            {
                if (ResolvePath(removed, _projectDirectory) is { } path)
                {
                    references.RemoveAll(entry => PathComparer.Instance.Equals(entry, path));
                }
            }

            if (IsFalse(Expand(Metadata(item, "ReferenceOutputAssembly")))
                || Expand(Metadata(item, "OutputItemType")).Equals("Analyzer", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            foreach (string entry in SplitList(include))
            {
                if (ResolvePath(entry, _projectDirectory) is { } path)
                {
                    references.Add(path);
                }
            }
        }

        private void ApplySdkPropsDefaults()
        {
            if (Property("BaseIntermediateOutputPath").Length == 0)
            {
                Set("BaseIntermediateOutputPath", "obj/");
            }

            if (Property("MSBuildProjectExtensionsPath").Length == 0)
            {
                Set("MSBuildProjectExtensionsPath", Property("BaseIntermediateOutputPath"));
            }

            string defines = Property("DefineConstants");
            Set("DefineConstants", (defines.Length > 0 ? defines + ";" : string.Empty) + "TRACE");
        }

        private void ApplySdkTargetsDefaults()
        {
            Set("DefineConstants", Property("DefineConstants") + ";" + Configuration.ToUpperInvariant());

            if (TargetFramework.Parse(Property("TargetFramework")) is { } framework)
            {
                SetDerived("TargetFrameworkIdentifier", framework.Identifier);
                SetDerived("TargetFrameworkVersion", "v" + framework.Version.ToString(2));
                if (framework.Platform is { } platform)
                {
                    SetDerived("TargetPlatformIdentifier", platform);
                }
            }
        }

        private void SetDerived(string name, string value)
        {
            if (Property(name).Length == 0)
            {
                Set(name, value);
            }
        }

        private void ImportNearest(string fileName)
        {
            string? directory = _projectDirectory;
            while (directory is not null)
            {
                string candidate = PathNormaliser.Normalise(Path.Combine(directory, fileName));
                if (File.Exists(candidate))
                {
                    Import(candidate);
                    return;
                }

                directory = Path.GetDirectoryName(directory) is { } parent ? PathNormaliser.Normalise(parent) : null;
            }
        }

        private void Import(string path)
        {
            if (!_imported.Add(path))
            {
                return;
            }

            XDocument? document = Load(path, out string? error);
            if (document is null)
            {
                _diagnostics.Add($"The MSBuild file '{path}' imported by '{_projectFile}' could not be read ({error}).");
                return;
            }

            string previous = _currentFile;
            WalkProperties(document.Root!, path);
            _currentFile = previous;
            SetThisFile(previous);
        }

        private void WalkProperties(XElement container, string file)
        {
            _currentFile = file;
            SetThisFile(file);
            foreach (XElement element in container.Elements())
            {
                switch (element.Name.LocalName)
                {
                    case "PropertyGroup":
                        if (Condition(element))
                        {
                            foreach (XElement property in element.Elements())
                            {
                                if (Condition(property) && !_globalProperties.Contains(property.Name.LocalName))
                                {
                                    Set(property.Name.LocalName, Expand(property.Value));
                                }
                            }
                        }

                        break;
                    case "ItemGroup":
                        _itemGroups.Add((element, file));
                        break;
                    case "Import":
                        ImportElement(element, file);
                        break;
                    case "ImportGroup":
                        if (Condition(element))
                        {
                            foreach (XElement import in element.Elements().Where(static child => child.Name.LocalName == "Import"))
                            {
                                ImportElement(import, file);
                            }
                        }

                        break;
                    case "Choose":
                        WalkChoose(element, file);
                        break;
                }
            }
        }

        private void WalkChoose(XElement choose, string file)
        {
            foreach (XElement branch in choose.Elements())
            {
                if (branch.Name.LocalName == "When" && Condition(branch))
                {
                    WalkProperties(branch, file);
                    return;
                }

                if (branch.Name.LocalName == "Otherwise")
                {
                    WalkProperties(branch, file);
                    return;
                }
            }
        }

        private void ImportElement(XElement import, string file)
        {
            if (import.Attribute("Sdk") is not null || !Condition(import))
            {
                return;
            }

            foreach (string entry in SplitList(Expand(Attribute(import, "Project"))))
            {
                if (entry.IndexOfAny(new[] { '*', '?' }) >= 0)
                {
                    continue;
                }

                string? path = ResolvePath(entry, PathNormaliser.Normalise(Path.GetDirectoryName(file)!));
                if (path is not null && File.Exists(path))
                {
                    Import(path);
                    _currentFile = file;
                    SetThisFile(file);
                }
            }
        }

        private static string ReadSdk(XElement root)
        {
            var names = new List<string>();
            if (root.Attribute("Sdk") is { } attribute)
            {
                names.AddRange(SplitList(attribute.Value));
            }

            names.AddRange(root.Elements()
                .Where(static element => element.Name.LocalName == "Sdk")
                .Select(static element => element.Attribute("Name")?.Value ?? string.Empty));
            names.AddRange(root.Elements()
                .Where(static element => element.Name.LocalName == "Import")
                .Select(static element => element.Attribute("Sdk")?.Value ?? string.Empty));

            string[] sdks = names
                .Select(static name => name.Split('/')[0].Trim())
                .Where(static name => name.Length > 0)
                .ToArray();
            return sdks.FirstOrDefault(static name => name.StartsWith("Microsoft.NET.Sdk", StringComparison.OrdinalIgnoreCase))
                ?? sdks.FirstOrDefault()
                ?? string.Empty;
        }

        private void Set(string name, string value) => _properties[name] = value;

        private void SetThisFile(string file)
        {
            string directory = PathNormaliser.Normalise(Path.GetDirectoryName(file)!);
            Set("MSBuildThisFile", Path.GetFileName(file));
            Set("MSBuildThisFileFullPath", file);
            Set("MSBuildThisFileName", Path.GetFileNameWithoutExtension(file));
            Set("MSBuildThisFileExtension", Path.GetExtension(file));
            Set("MSBuildThisFileDirectory", directory.EndsWith('/') ? directory : directory + "/");
        }

        private string CurrentDirectory => PathNormaliser.Normalise(Path.GetDirectoryName(_currentFile)!);

        private bool Condition(XElement element)
        {
            string? condition = element.Attribute("Condition")?.Value;
            if (string.IsNullOrWhiteSpace(condition))
            {
                return true;
            }

            try
            {
                return new ConditionParser(condition, this).Parse();
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static string Attribute(XElement element, string name) => element.Attribute(name)?.Value ?? string.Empty;

        private static string Metadata(XElement element, string name) =>
            element.Attribute(name)?.Value
            ?? element.Elements().FirstOrDefault(child => child.Name.LocalName == name)?.Value
            ?? string.Empty;

        /// <summary>Expands <c>$(…)</c> property references; item (<c>@(…)</c>) and metadata (<c>%(…)</c>) references expand to nothing.</summary>
        public string Expand(string text)
        {
            if (text.IndexOf('(', StringComparison.Ordinal) < 0)
            {
                return text.Trim();
            }

            var builder = new StringBuilder(text.Length);
            int index = 0;
            while (index < text.Length)
            {
                char current = text[index];
                if ((current == '$' || current == '@' || current == '%') && index + 1 < text.Length && text[index + 1] == '(')
                {
                    int end = Closing(text, index + 1);
                    if (end < 0)
                    {
                        builder.Append(text, index, text.Length - index);
                        break;
                    }

                    if (current == '$')
                    {
                        builder.Append(EvaluateProperty(text.Substring(index + 2, end - index - 2).Trim()));
                    }

                    index = end + 1;
                }
                else
                {
                    builder.Append(current);
                    index++;
                }
            }

            return builder.ToString().Trim();
        }

        /// <summary>The index of the parenthesis closing the one at <paramref name="open"/>, skipping quoted text.</summary>
        private static int Closing(string text, int open)
        {
            int depth = 0;
            char quote = '\0';
            for (int index = open; index < text.Length; index++)
            {
                char current = text[index];
                if (quote != '\0')
                {
                    if (current == quote)
                    {
                        quote = '\0';
                    }

                    continue;
                }

                switch (current)
                {
                    case '\'' or '"' or '`':
                        quote = current;
                        break;
                    case '(':
                        depth++;
                        break;
                    case ')':
                        depth--;
                        if (depth == 0)
                        {
                            return index;
                        }

                        break;
                }
            }

            return -1;
        }

        private string EvaluateProperty(string expression)
        {
            if (expression.StartsWith('['))
            {
                return EvaluateStaticFunction(expression);
            }

            int length = 0;
            while (length < expression.Length && (char.IsAsciiLetterOrDigit(expression[length]) || expression[length] is '_' or '-'))
            {
                length++;
            }

            string name = expression[..length];
            string value = _properties.TryGetValue(name, out string? defined)
                ? defined
                : Environment.GetEnvironmentVariable(name) ?? string.Empty;
            return ApplyMethods(value, expression[length..]);
        }

        private string ApplyMethods(string value, string chain)
        {
            string rest = chain.Trim();
            while (rest.StartsWith('.'))
            {
                rest = rest[1..];
                int nameLength = 0;
                while (nameLength < rest.Length && (char.IsAsciiLetterOrDigit(rest[nameLength]) || rest[nameLength] == '_'))
                {
                    nameLength++;
                }

                string method = rest[..nameLength];
                rest = rest[nameLength..].TrimStart();
                string[] arguments = Array.Empty<string>();
                if (rest.StartsWith('('))
                {
                    int end = Closing(rest, 0);
                    if (end < 0)
                    {
                        return string.Empty;
                    }

                    arguments = Arguments(rest[1..end]);
                    rest = rest[(end + 1)..].TrimStart();
                }

                value = StringMethod(value, method, arguments);
            }

            return value;
        }

        private static string StringMethod(string value, string method, string[] arguments)
        {
            string First() => arguments.Length > 0 ? arguments[0] : string.Empty;
            return method switch
            {
                "ToUpper" or "ToUpperInvariant" => value.ToUpperInvariant(),
                "ToLower" or "ToLowerInvariant" => value.ToLowerInvariant(),
                "Trim" => arguments.Length == 0 ? value.Trim() : value.Trim(First().ToCharArray()),
                "TrimStart" => arguments.Length == 0 ? value.TrimStart() : value.TrimStart(First().ToCharArray()),
                "TrimEnd" => arguments.Length == 0 ? value.TrimEnd() : value.TrimEnd(First().ToCharArray()),
                "Replace" when arguments.Length == 2 && arguments[0].Length > 0 => value.Replace(arguments[0], arguments[1], StringComparison.Ordinal),
                "StartsWith" => Bool(value.StartsWith(First(), StringComparison.Ordinal)),
                "EndsWith" => Bool(value.EndsWith(First(), StringComparison.Ordinal)),
                "Contains" => Bool(value.Contains(First(), StringComparison.Ordinal)),
                "Equals" => Bool(value.Equals(First(), StringComparison.Ordinal)),
                "IndexOf" => value.IndexOf(First(), StringComparison.Ordinal).ToString(CultureInfo.InvariantCulture),
                "Substring" => Substring(value, arguments),
                "Length" => value.Length.ToString(CultureInfo.InvariantCulture),
                "ToString" => value,
                _ => string.Empty,
            };
        }

        private static string Substring(string value, string[] arguments)
        {
            if (arguments.Length == 0 || !int.TryParse(arguments[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int start)
                || start < 0 || start > value.Length)
            {
                return string.Empty;
            }

            if (arguments.Length > 1 && int.TryParse(arguments[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int length))
            {
                return length >= 0 && start + length <= value.Length ? value.Substring(start, length) : string.Empty;
            }

            return value[start..];
        }

        private string EvaluateStaticFunction(string expression)
        {
            int close = expression.IndexOf(']', StringComparison.Ordinal);
            if (close < 0 || !expression[(close + 1)..].StartsWith("::", StringComparison.Ordinal))
            {
                return string.Empty;
            }

            string type = expression[1..close].Trim();
            string rest = expression[(close + 3)..].Trim();
            int nameLength = 0;
            while (nameLength < rest.Length && (char.IsAsciiLetterOrDigit(rest[nameLength]) || rest[nameLength] == '_'))
            {
                nameLength++;
            }

            string method = rest[..nameLength];
            rest = rest[nameLength..].TrimStart();
            string[] arguments = Array.Empty<string>();
            string chain = string.Empty;
            if (rest.StartsWith('('))
            {
                int end = Closing(rest, 0);
                if (end < 0)
                {
                    return string.Empty;
                }

                arguments = Arguments(rest[1..end]);
                chain = rest[(end + 1)..];
            }

            string result = (type, method) switch
            {
                ("MSBuild", "GetPathOfFileAbove") => FileAbove(Arg(arguments, 0), arguments.Length > 1 ? Arg(arguments, 1) : CurrentDirectory) ?? string.Empty,
                ("MSBuild", "GetDirectoryNameOfFileAbove") => FileAbove(Arg(arguments, 1), Arg(arguments, 0)) is { } found
                    ? PathNormaliser.Normalise(Path.GetDirectoryName(found)!)
                    : string.Empty,
                ("MSBuild", "IsTargetFrameworkCompatible") => Bool(IsCompatible(Arg(arguments, 0), Arg(arguments, 1))),
                ("MSBuild", "GetTargetFrameworkIdentifier") => TargetFramework.Parse(Arg(arguments, 0))?.Identifier ?? string.Empty,
                ("MSBuild", "GetTargetFrameworkVersion") => TargetFramework.Parse(Arg(arguments, 0))?.Version.ToString(2) ?? string.Empty,
                ("MSBuild", "GetTargetPlatformIdentifier") => TargetFramework.Parse(Arg(arguments, 0))?.Platform ?? string.Empty,
                ("MSBuild", "VersionGreaterThanOrEquals") => Bool(CompareVersions(Arg(arguments, 0), Arg(arguments, 1)) >= 0),
                ("MSBuild", "VersionGreaterThan") => Bool(CompareVersions(Arg(arguments, 0), Arg(arguments, 1)) > 0),
                ("MSBuild", "VersionLessThan") => Bool(CompareVersions(Arg(arguments, 0), Arg(arguments, 1)) < 0),
                ("MSBuild", "VersionLessThanOrEquals") => Bool(CompareVersions(Arg(arguments, 0), Arg(arguments, 1)) <= 0),
                ("MSBuild", "VersionEquals") => Bool(CompareVersions(Arg(arguments, 0), Arg(arguments, 1)) == 0),
                ("MSBuild", "VersionNotEquals") => Bool(CompareVersions(Arg(arguments, 0), Arg(arguments, 1)) != 0),
                ("MSBuild", "EnsureTrailingSlash") => Arg(arguments, 0) is { Length: > 0 } path && !path.EndsWith('/') && !path.EndsWith('\\') ? path + "/" : Arg(arguments, 0),
                ("MSBuild", "NormalizeDirectory") => Combine(arguments) is { Length: > 0 } directory ? directory.TrimEnd('/') + "/" : string.Empty,
                ("MSBuild", "NormalizePath") => Combine(arguments),
                ("MSBuild", "ValueOrDefault") => Arg(arguments, 0).Length > 0 ? Arg(arguments, 0) : Arg(arguments, 1),
                ("MSBuild", "IsOSPlatform" or "IsOsPlatform") => Bool(IsPlatform(Arg(arguments, 0))),
                ("MSBuild", "IsOSUnixLike" or "IsOsUnixLike") => Bool(!OperatingSystem.IsWindows()),
                ("MSBuild", "Escape" or "Unescape") => Arg(arguments, 0),
                ("System.IO.Path", "Combine") => Combine(arguments),
                ("System.IO.Path", "GetFullPath") => Combine(arguments),
                ("System.IO.Path", "GetDirectoryName") => Path.GetDirectoryName(Arg(arguments, 0)) is { } parent ? PathNormaliser.Normalise(parent) : string.Empty,
                ("System.IO.Path", "GetFileName") => Path.GetFileName(Arg(arguments, 0)),
                ("System.IO.Path", "GetFileNameWithoutExtension") => Path.GetFileNameWithoutExtension(Arg(arguments, 0)),
                ("System.IO.Path", "GetExtension") => Path.GetExtension(Arg(arguments, 0)),
                ("System.IO.Path", "DirectorySeparatorChar") => "/",
                ("System.IO.File", "Exists") => Bool(ResolvePath(Arg(arguments, 0), CurrentDirectory) is { } file && File.Exists(file)),
                ("System.IO.Directory", "Exists") => Bool(ResolvePath(Arg(arguments, 0), CurrentDirectory) is { } folder && Directory.Exists(folder)),
                ("System.String", "IsNullOrEmpty") => Bool(Arg(arguments, 0).Length == 0),
                ("System.String", "IsNullOrWhiteSpace") => Bool(string.IsNullOrWhiteSpace(Arg(arguments, 0))),
                ("System.String", "Concat") => string.Concat(arguments),
                ("System.String", "Copy") => Arg(arguments, 0),
                ("System.Environment", "GetEnvironmentVariable") => Environment.GetEnvironmentVariable(Arg(arguments, 0)) ?? string.Empty,
                _ => string.Empty,
            };

            return ApplyMethods(result, chain);
        }

        private static string Arg(string[] arguments, int index) => index < arguments.Length ? arguments[index] : string.Empty;

        private string Combine(string[] arguments)
        {
            string combined = string.Empty;
            foreach (string argument in arguments.Where(static argument => argument.Length > 0))
            {
                combined = combined.Length == 0 ? argument : Path.Combine(combined, argument);
            }

            return combined.Length == 0 ? string.Empty : ResolvePath(combined, CurrentDirectory) ?? string.Empty;
        }

        /// <summary>Splits a function's argument list on top-level commas and expands each argument.</summary>
        private string[] Arguments(string text)
        {
            var arguments = new List<string>();
            int depth = 0;
            char quote = '\0';
            int start = 0;
            for (int index = 0; index <= text.Length; index++)
            {
                char current = index < text.Length ? text[index] : ',';
                if (quote != '\0')
                {
                    if (current == quote)
                    {
                        quote = '\0';
                    }

                    continue;
                }

                if (current is '\'' or '"' or '`')
                {
                    quote = current;
                }
                else if (current == '(')
                {
                    depth++;
                }
                else if (current == ')')
                {
                    depth--;
                }
                else if (current == ',' && depth == 0)
                {
                    string argument = text[start..index].Trim();
                    if (argument.Length >= 2 && argument[0] is '\'' or '"' or '`' && argument[^1] == argument[0])
                    {
                        argument = argument[1..^1];
                    }

                    arguments.Add(Expand(argument));
                    start = index + 1;
                }
            }

            if (arguments.Count == 1 && arguments[0].Length == 0 && text.Trim().Length == 0)
            {
                return Array.Empty<string>();
            }

            return arguments.ToArray();
        }

        private static string? FileAbove(string fileName, string startDirectory)
        {
            if (fileName.Length == 0)
            {
                return null;
            }

            string? directory = startDirectory.Length == 0 ? null : Path.GetFullPath(startDirectory);
            while (directory is not null)
            {
                string candidate = Path.Combine(directory, fileName);
                if (File.Exists(candidate))
                {
                    return PathNormaliser.Normalise(Path.GetFullPath(candidate));
                }

                directory = Path.GetDirectoryName(directory);
            }

            return null;
        }

        private static bool IsCompatible(string target, string candidate)
        {
            TargetFramework? to = TargetFramework.Parse(target);
            TargetFramework? from = TargetFramework.Parse(candidate);
            if (to is null || from is null)
            {
                return false;
            }

            if (to.Identifier == from.Identifier)
            {
                return from.Version <= to.Version;
            }

            return from.Identifier == TargetFramework.NetStandard
                && ((to.Identifier == TargetFramework.NetCoreApp && to.Version >= new Version(2, 0) && from.Version <= new Version(2, 1))
                    || (to.Identifier == TargetFramework.NetFramework && to.Version >= new Version(4, 6, 1) && from.Version <= new Version(2, 0)));
        }

        private static bool IsPlatform(string name) => name.ToUpperInvariant() switch
        {
            "WINDOWS" => OperatingSystem.IsWindows(),
            "OSX" or "MACOS" => OperatingSystem.IsMacOS(),
            "LINUX" => OperatingSystem.IsLinux(),
            "FREEBSD" => OperatingSystem.IsFreeBSD(),
            _ => false,
        };

        /// <summary>Compares two versions or numbers; text that is neither compares as zero.</summary>
        internal static int CompareVersions(string left, string right)
        {
            Version? first = ParseVersion(left);
            Version? second = ParseVersion(right);
            if (first is null || second is null)
            {
                return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
            }

            return first.CompareTo(second);
        }

        private static Version? ParseVersion(string text)
        {
            string trimmed = text.Trim().TrimStart('v', 'V');
            int dash = trimmed.IndexOf('-', StringComparison.Ordinal);
            if (dash >= 0)
            {
                trimmed = trimmed[..dash];
            }

            if (Version.TryParse(trimmed, out Version? version))
            {
                return Normalise(version);
            }

            return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int major) && major >= 0
                ? new Version(major, 0, 0, 0)
                : null;
        }

        private static Version Normalise(Version version) =>
            new(version.Major, Math.Max(version.Minor, 0), Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

        internal static string Bool(bool value) => value ? "true" : "false";

        internal static bool IsTrue(string value) => value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

        internal static bool IsFalse(string value) => value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase);

        private static bool IsIdentifier(string symbol) =>
            symbol.Length > 0
            && (char.IsLetter(symbol[0]) || symbol[0] == '_')
            && symbol.All(static character => char.IsLetterOrDigit(character) || character == '_');

        /// <summary>
        /// Resolves an MSBuild path against <paramref name="baseDirectory"/>: separators normalised,
        /// <c>..</c> collapsed. Returns <see langword="null"/> for an empty path or one that is not a
        /// valid path on this platform.
        /// </summary>
        internal static string? ResolvePath(string path, string baseDirectory)
        {
            string trimmed = path.Trim();
            if (trimmed.Length == 0)
            {
                return null;
            }

            try
            {
                string normalised = trimmed.Replace('\\', '/');
                string combined = Path.IsPathRooted(normalised) ? normalised : Path.Combine(baseDirectory, normalised);
                return PathNormaliser.Normalise(Path.GetFullPath(combined));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        /// <summary>
        /// A recursive-descent parser and evaluator for one MSBuild condition. Throws
        /// <see cref="FormatException"/> for text outside the supported subset, which the caller
        /// treats as a false condition.
        /// </summary>
        private sealed class ConditionParser
        {
            private readonly string _text;
            private readonly Evaluation _evaluation;
            private int _position;

            public ConditionParser(string text, Evaluation evaluation)
            {
                _text = text;
                _evaluation = evaluation;
            }

            public bool Parse()
            {
                bool result = ParseOr();
                SkipWhitespace();
                if (_position != _text.Length)
                {
                    throw new FormatException("Unexpected text in condition.");
                }

                return result;
            }

            private bool ParseOr()
            {
                bool result = ParseAnd();
                while (TryKeyword("or"))
                {
                    bool right = ParseAnd();
                    result = result || right;
                }

                return result;
            }

            private bool ParseAnd()
            {
                bool result = ParseNot();
                while (TryKeyword("and"))
                {
                    bool right = ParseNot();
                    result = result && right;
                }

                return result;
            }

            private bool ParseNot()
            {
                SkipWhitespace();
                if (Peek() == '!' && PeekAt(1) != '=')
                {
                    _position++;
                    return !ParseNot();
                }

                return ParsePrimary();
            }

            private bool ParsePrimary()
            {
                SkipWhitespace();
                if (Peek() == '(')
                {
                    _position++;
                    bool inner = ParseOr();
                    SkipWhitespace();
                    Expect(')');
                    return inner;
                }

                if (TryFunction(out bool functionResult))
                {
                    return functionResult;
                }

                string left = ParseOperand();
                SkipWhitespace();
                string? comparison = TryComparison();
                if (comparison is null)
                {
                    return ToBoolean(left);
                }

                string right = ParseOperand();
                return comparison switch
                {
                    "==" => left.Equals(right, StringComparison.OrdinalIgnoreCase),
                    "!=" => !left.Equals(right, StringComparison.OrdinalIgnoreCase),
                    "<" => CompareVersions(left, right) < 0,
                    ">" => CompareVersions(left, right) > 0,
                    "<=" => CompareVersions(left, right) <= 0,
                    _ => CompareVersions(left, right) >= 0,
                };
            }

            private bool TryFunction(out bool result)
            {
                result = false;
                foreach (string name in new[] { "Exists", "HasTrailingSlash" })
                {
                    if (string.Compare(_text, _position, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) != 0)
                    {
                        continue;
                    }

                    int after = _position + name.Length;
                    while (after < _text.Length && char.IsWhiteSpace(_text[after]))
                    {
                        after++;
                    }

                    if (after >= _text.Length || _text[after] != '(')
                    {
                        continue;
                    }

                    int end = Closing(_text, after);
                    if (end < 0)
                    {
                        throw new FormatException("Unclosed function call in condition.");
                    }

                    string argument = _text[(after + 1)..end].Trim();
                    if (argument.Length >= 2 && argument[0] is '\'' or '"' && argument[^1] == argument[0])
                    {
                        argument = argument[1..^1];
                    }

                    string value = _evaluation.Expand(argument);
                    _position = end + 1;
                    result = name == "Exists"
                        ? value.Length > 0 && ResolvePath(value, _evaluation.CurrentDirectory) is { } path && (File.Exists(path) || Directory.Exists(path))
                        : value.EndsWith('/') || value.EndsWith('\\');
                    return true;
                }

                return false;
            }

            private string ParseOperand()
            {
                SkipWhitespace();
                char current = Peek();
                if (current is '\'' or '"' or '`')
                {
                    int end = _text.IndexOf(current, _position + 1);
                    if (end < 0)
                    {
                        throw new FormatException("Unclosed quote in condition.");
                    }

                    string quoted = _text[(_position + 1)..end];
                    _position = end + 1;
                    return _evaluation.Expand(quoted);
                }

                if (current is '$' or '@' or '%' && PeekAt(1) == '(')
                {
                    int end = Closing(_text, _position + 1);
                    if (end < 0)
                    {
                        throw new FormatException("Unclosed property reference in condition.");
                    }

                    string reference = _text[_position..(end + 1)];
                    _position = end + 1;
                    return _evaluation.Expand(reference);
                }

                int start = _position;
                while (_position < _text.Length && (char.IsLetterOrDigit(_text[_position]) || _text[_position] is '.' or '_' or '-'))
                {
                    _position++;
                }

                if (start == _position)
                {
                    throw new FormatException("Expected an operand in condition.");
                }

                return _text[start.._position];
            }

            private string? TryComparison()
            {
                foreach (string candidate in new[] { "==", "!=", "<=", ">=", "<", ">" })
                {
                    if (string.CompareOrdinal(_text, _position, candidate, 0, candidate.Length) == 0)
                    {
                        _position += candidate.Length;
                        return candidate;
                    }
                }

                return null;
            }

            private bool TryKeyword(string keyword)
            {
                SkipWhitespace();
                if (string.Compare(_text, _position, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) == 0
                    && (_position + keyword.Length == _text.Length || !char.IsLetterOrDigit(_text[_position + keyword.Length])))
                {
                    _position += keyword.Length;
                    return true;
                }

                return false;
            }

            private static bool ToBoolean(string value) => value.Trim().ToLowerInvariant() switch
            {
                "true" or "on" or "yes" or "!false" => true,
                "false" or "off" or "no" or "!true" => false,
                _ => throw new FormatException("Operand is not a boolean."),
            };

            private void Expect(char expected)
            {
                if (Peek() != expected)
                {
                    throw new FormatException($"Expected '{expected}' in condition.");
                }

                _position++;
            }

            private char Peek() => _position < _text.Length ? _text[_position] : '\0';

            private char PeekAt(int offset) => _position + offset < _text.Length ? _text[_position + offset] : '\0';

            private void SkipWhitespace()
            {
                while (_position < _text.Length && char.IsWhiteSpace(_text[_position]))
                {
                    _position++;
                }
            }
        }
    }
}

/// <summary>
/// Compares absolute file paths the way the platform's default file system does: ignoring case on
/// Windows and macOS, exactly on other systems.
/// </summary>
internal sealed class PathComparer : IEqualityComparer<string>
{
    /// <summary>The single instance.</summary>
    public static readonly PathComparer Instance = new();

    private static readonly StringComparer Comparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private PathComparer()
    {
    }

    /// <inheritdoc/>
    public bool Equals(string? x, string? y) => Comparer.Equals(x, y);

    /// <inheritdoc/>
    public int GetHashCode(string obj) => Comparer.GetHashCode(obj);
}
