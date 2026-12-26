using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

// Headless contract check against the REAL game interop assemblies:
// verifies that every Harmony target in src/OpenNestCoop exists (with the requested
// overload) in both BepInEx and MelonLoader interop sets, plus a curated list of
// members the sync modules depend on. Needs no Unity runtime - only metadata.
internal static class InteropContractChecks
{
    private static readonly (string Type, string[] Members)[] CriticalMembers =
    {
        ("CounterBatteryTimer", new[] { "Instance", "CaptureMissionState", "RestoreMissionState", "Update", "Init", "StartTimer", "UnpauseTimer", "PauseTimer", "AddTime", "SetTime", "PermanentlyStop", "totalDurationSeconds", "TimeRemaining", "IsRunning", "IsExpired", "IsPermanentlyStopped", "onTimerTick" }),
        ("CounterBatterySaveData", new[] { "Exists", "TotalDurationSeconds", "RemainingSeconds", "Running", "Expired", "PermanentlyStopped" }),
        ("CylinderShellSelector", new[] { "rotationPending", "artilleryReloadController", "shellPrefabs", "OnLoadButtonClicked", "OnMoveButtonClicked" }),
        ("ShellDefinition", new[] { "ShellId", "BlueprintPrefab" }),
        ("GunController", new[] { "RequestFire", "FireShell", "SetDesiredElevation", "DesiredElevationAngle", "CurrentElevation", "ChamberedShellBlueprint" }),
        ("MissionManager", new[] { "CurrentMission", "CurrentMissionSceneName", "FinishMission", "MarkMissionComplete", "MarkMissionFailed", "ReloadCurrentMission", "ReturnToMap", "EndOperationAndReturnToMenu", "StartOperation", "LoadMission" }),
        ("FireMission", new[] { "GenerateMission", "MoveMapEntity" }),
        ("MissionGraph", new[] { "OnMissionLoaded", "MissionID", "SceneReference" }),
        ("Teleprinter", new[] { "SubmitLines", "AppendInstant", "ClearAll", "ClearAlarm" }),
        ("TurretController", new[] { "guns", "Instance", "MoveTurret", "SetTurretLocation" }),
    };

    private sealed record Target(string Type, string Method, string[] Parameters);

    internal static int Run(string gameDir, string clientDir)
    {
        int passed = 0;
        var targets = ScanTargets(FindRepoRoot());
        if (targets.Count == 0) throw new Exception("Interop contract scan found no Harmony targets");

        foreach (var (label, interopDir) in new[]
        {
            ("BepInEx", string.IsNullOrEmpty(gameDir) ? null : Path.Combine(gameDir, "BepInEx", "interop")),
            ("MelonLoader", string.IsNullOrEmpty(clientDir) ? null : Path.Combine(clientDir, "MelonLoader", "Il2CppAssemblies")),
        })
        {
            if (interopDir == null || !Directory.Exists(interopDir))
            {
                Console.WriteLine($"[interop] {label}: skipped (directory not configured or missing: {interopDir ?? "<not set>"})");
                continue;
            }

            var index = InteropIndex.Load(interopDir);
            var failures = new List<string>();
            foreach (var target in targets)
            {
                string problem = index.CheckTarget(target);
                if (problem == null) { passed++; continue; }
                failures.Add(problem);
            }
            foreach (var (type, members) in CriticalMembers)
            {
                if (!index.Types.ContainsKey(type)) { failures.Add($"missing type {type} (critical member contract)"); continue; }
                var info = index.Types[type];
                foreach (var member in members)
                {
                    if (info.Members.Contains(member)) passed++;
                    else failures.Add($"missing member {type}.{member} (critical member contract)");
                }
            }
            if (failures.Count > 0)
                throw new Exception($"[interop] {label} contract failed ({failures.Count}):\n  " + string.Join("\n  ", failures.Take(40)));
            Console.WriteLine($"[interop] {label}: {targets.Count} Harmony targets + {CriticalMembers.Sum(c => c.Members.Length)} critical members verified across {index.DllCount} assemblies");
        }
        return passed;
    }

    private static string FindRepoRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "src", "OpenNestCoop", "Patches", "HarmonyPatches.cs"))) return dir.FullName;
                dir = dir.Parent;
            }
        }
        throw new Exception("Repository root not found (expected src/OpenNestCoop/Patches/HarmonyPatches.cs)");
    }

    private static List<Target> ScanTargets(string repoRoot)
    {
        var targets = new HashSet<(string, string, string)>();
        var root = Path.Combine(repoRoot, "src", "OpenNestCoop");
        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                || file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
            string text = StripLineComments(File.ReadAllText(file));
            if (!text.Contains("TryPatch") && !text.Contains("AccessTools.Method")) continue;

            var variables = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(text, @"\b(\w+)\s*=\s*typeof\s*\(\s*([A-Za-z0-9_.]+)\s*\)"))
                variables[m.Groups[1].Value] = SimpleType(m.Groups[2].Value);

            // TryPatch(typeof(T), "Method", ... [parameters: new[] { typeof(A), ... }])
            foreach (Match m in Regex.Matches(text, @"TryPatch\s*\(\s*typeof\s*\(\s*([A-Za-z0-9_.]+)\s*\)\s*,\s*""([^""]+)""([^;]*?)\)\s*;", RegexOptions.Singleline))
            {
                string type = SimpleType(m.Groups[1].Value);
                string method = m.Groups[2].Value;
                if (IsOwnType(type)) continue;
                targets.Add((type, method, ParamSignature(m.Groups[3].Value)));
            }

            // AccessTools.Method(typeof(T), "Method"[, new[] { typeof(A), ... }])
            foreach (Match m in Regex.Matches(text, @"AccessTools\.Method\s*\(\s*typeof\s*\(\s*([A-Za-z0-9_.]+)\s*\)\s*,\s*""([^""]+)""(?:\s*,\s*new\s*\[\s*\]\s*\{([^}]*)\})?"))
            {
                string type = SimpleType(m.Groups[1].Value);
                if (IsOwnType(type)) continue;
                string parameters = ParamList(m.Groups[3].Value);
                targets.Add((type, m.Groups[2].Value, parameters == "" ? null : parameters));
            }

            // AccessTools.Method(variable, "Method"[, new[] { ... }]) where variable = typeof(T)
            foreach (Match m in Regex.Matches(text, @"AccessTools\.Method\s*\(\s*(\w+)\s*,\s*""([^""]+)""(?:\s*,\s*new\s*\[\s*\]\s*\{([^}]*)\})?"))
            {
                if (!variables.TryGetValue(m.Groups[1].Value, out string type) || IsOwnType(type)) continue;
                string parameters = ParamList(m.Groups[3].Value);
                targets.Add((type, m.Groups[2].Value, parameters == "" ? null : parameters));
            }
        }
        return targets.Select(t => new Target(t.Item1, t.Item2, t.Item3 == "" ? null : t.Item3.Split('|'))).ToList();
    }

    private static bool IsOwnType(string type) => type is "HarmonyPatches" or "OncMissionHooks" or "OncMissionEventHooks" or "OncMissionCardInjector" or "NestSync";

    private static string SimpleType(string expression)
    {
        int dot = expression.LastIndexOf('.');
        return dot >= 0 ? expression.Substring(dot + 1) : expression;
    }

    private static string StripLineComments(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw;
            int idx = line.IndexOf("//", StringComparison.Ordinal);
            if (idx >= 0) line = line.Substring(0, idx);
            sb.AppendLine(line);
        }
        return sb.ToString();
    }

    // Returns "" when the call has no explicit overload, otherwise normalized parameter type names joined by '|'.
    private static string ParamSignature(string rest)
    {
        var m = Regex.Match(rest, @"parameters\s*:\s*new\s*\[\s*\]\s*\{([^}]*)\}");
        if (!m.Success) return "";
        return ParamList(m.Groups[1].Value);
    }

    private static string ParamList(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var names = new List<string>();
        foreach (Match t in Regex.Matches(raw, @"typeof\s*\(\s*([A-Za-z0-9_.]+)\s*\)"))
            names.Add(NormalizeType(SimpleType(t.Groups[1].Value)));
        return string.Join("|", names);
    }

    private static string NormalizeType(string name) => name switch
    {
        "bool" => "Boolean",
        "byte" => "Byte",
        "sbyte" => "SByte",
        "short" => "Int16",
        "ushort" => "UInt16",
        "int" => "Int32",
        "uint" => "UInt32",
        "long" => "Int64",
        "ulong" => "UInt64",
        "float" => "Single",
        "double" => "Double",
        "char" => "Char",
        "string" => "String",
        "object" => "Object",
        _ => name,
    };

    private sealed class TypeInfo
    {
        internal readonly HashSet<string> Members = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, List<string[]>> Methods = new(StringComparer.Ordinal);
    }

    private sealed class InteropIndex
    {
        internal readonly Dictionary<string, TypeInfo> Types = new(StringComparer.Ordinal);
        internal int DllCount;

        internal static InteropIndex Load(string directory)
        {
            var index = new InteropIndex();
            foreach (string file in Directory.EnumerateFiles(directory, "*.dll"))
            {
                try
                {
                    using var stream = File.OpenRead(file);
                    using var pe = new PEReader(stream);
                    if (!pe.HasMetadata) continue;
                    var md = pe.GetMetadataReader();
                    index.DllCount++;
                    foreach (var typeHandle in md.TypeDefinitions)
                    {
                        var type = md.GetTypeDefinition(typeHandle);
                        string name = md.GetString(type.Name);
                        if (name.Length == 0 || name[0] == '<') continue;
                        if (!index.Types.TryGetValue(name, out var info)) index.Types[name] = info = new TypeInfo();
                        foreach (var methodHandle in type.GetMethods())
                        {
                            var method = md.GetMethodDefinition(methodHandle);
                            string methodName = md.GetString(method.Name);
                            info.Members.Add(methodName);
                            if (methodName.StartsWith("get_", StringComparison.Ordinal) || methodName.StartsWith("set_", StringComparison.Ordinal))
                                info.Members.Add(methodName.Substring(4));
                            var sig = method.DecodeSignature(SignatureTypeProvider.Instance, null);
                            if (!info.Methods.TryGetValue(methodName, out var list)) info.Methods[methodName] = list = new List<string[]>();
                            list.Add(sig.ParameterTypes.ToArray());
                        }
                        foreach (var propertyHandle in type.GetProperties())
                            info.Members.Add(md.GetString(md.GetPropertyDefinition(propertyHandle).Name));
                        foreach (var fieldHandle in type.GetFields())
                            info.Members.Add(md.GetString(md.GetFieldDefinition(fieldHandle).Name));
                        foreach (var eventHandle in type.GetEvents())
                            info.Members.Add(md.GetString(md.GetEventDefinition(eventHandle).Name));
                    }
                }
                catch
                {
                    // Native/unmanaged DLLs or unreadable metadata are not part of the interop surface.
                }
            }
            return index;
        }

        internal string CheckTarget(Target target)
        {
            if (!Types.TryGetValue(target.Type, out var info)) return $"missing type {target.Type} ({target.Type}.{target.Method})";
            if (!info.Methods.TryGetValue(target.Method, out var allOverloads) || allOverloads.Count == 0)
                return info.Members.Contains(target.Method) ? null : $"missing method {target.Type}.{target.Method}";
            // Newer interop assemblies define the same type in both the global namespace and Il2Cpp.*;
            // identical parameter signatures must not be reported as ambiguous overloads.
            var overloads = allOverloads.GroupBy(p => string.Join("\u001f", p)).Select(g => g.First()).ToList();
            if (target.Parameters == null)
            {
                if (overloads.Count > 1)
                    return $"ambiguous overloads {target.Type}.{target.Method}: {string.Join(" | ", overloads.Select(Format))}";
                return null;
            }
            if (overloads.Any(p => p.Length == target.Parameters.Length && p.Zip(target.Parameters).All(x => x.First == x.Second))) return null;
            return $"missing overload {target.Type}.{target.Method}({string.Join(", ", target.Parameters)}) — found {string.Join(" | ", overloads.Select(Format))}";

            static string Format(string[] p) => "(" + string.Join(", ", p) + ")";
        }
    }

    private sealed class SignatureTypeProvider : ISignatureTypeProvider<string, object>
    {
        internal static readonly SignatureTypeProvider Instance = new();
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType;
        public string GetGenericMethodParameter(object genericContext, int index) => "!!" + index;
        public string GetGenericTypeParameter(object genericContext, int index) => "!" + index;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeDefinition(handle).Name);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeReference(handle).Name);
        public string GetTypeFromSpecification(MetadataReader reader, object genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => "spec";
    }
}
