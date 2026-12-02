using System.Reflection;
using System.Reflection.Emit;
using PearlPhotos.Import;

namespace PearlPhotos.Tests;

/// <summary>
/// Pearl only reads from an iPhone (T64). These tests read the compiled code of the importer, the helper and the
/// desktop app (lambdas and async methods included) and fail if a call that could change the device ever appears: a
/// WPD delete, property write, new object or resource, raw command, move or copy, or a Shell verb that copies or moves.
/// The COM interfaces may declare such methods; nothing may call them. And the device is opened read-only.
/// </summary>
public sealed class IPhoneReadOnlyGuardTests
{
    private static readonly HashSet<string> DeviceWrites = new(StringComparer.Ordinal)
    {
        "Delete",
        "SetValues",
        "CreateObjectWithPropertiesOnly",
        "CreateObjectWithPropertiesAndData",
        "CreateResource",
        "SendCommand",
        "Move",
        "Copy",
        "UpdateObjectWithPropertiesAndData",
        // Bulk property writes: T73a declares the bulk interface to read many objects in one request.
        "QueueSetValuesByObjectList"
    };

    private static readonly HashSet<string> ShellWriteVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "CopyHere",
        "MoveHere",
        "InvokeVerb",
        "InvokeVerbEx"
    };

    private static readonly Assembly[] Scanned =
    [
        typeof(WpdPortableDeviceApi).Assembly,
        typeof(PearlPhotos.App.AssemblyMarker).Assembly,
        typeof(PearlPhotos.Desktop.LibraryShellViewModel).Assembly
    ];

    [Trait("Category", "Slow")]
    [Fact]
    public void Nothing_in_Pearl_calls_a_WPD_method_that_could_change_the_iPhone()
    {
        var calls = Scanned.SelectMany(CallsIn).ToList();

        var writes = calls
            .Where(call => IsDeviceInterface(call.Target.DeclaringType) && DeviceWrites.Contains(call.Target.Name))
            .Select(call => $"{call.Caller} calls {call.Target.DeclaringType!.Name}.{call.Target.Name}")
            .ToList();
        Assert.Empty(writes);

        // The scan itself works: it sees the reads Pearl does make.
        Assert.Contains(calls, call => call.Target.DeclaringType?.Name == "IPortableDeviceProperties" && call.Target.Name == "GetValues");
        Assert.Contains(calls, call => call.Target.DeclaringType?.Name == "IPortableDeviceResources" && call.Target.Name == "GetStream");
    }

    [Fact]
    public void Nothing_in_Pearl_names_a_Shell_verb_that_copies_or_moves()
    {
        var verbs = Scanned
            .SelectMany(StringsIn)
            .Where(found => ShellWriteVerbs.Contains(found.Value))
            .Select(found => $"{found.Method}: '{found.Value}'")
            .ToList();

        Assert.Empty(verbs);
    }

    [Fact]
    public void The_iPhone_is_opened_in_one_place_and_only_with_the_read_only_client_information()
    {
        var opens = CallsIn(typeof(WpdPortableDeviceApi).Assembly)
            .Where(call => call.Target.DeclaringType?.Name == "IPortableDevice" && call.Target.Name == "Open")
            .Select(call => call.Caller)
            .Distinct()
            .ToList();
        Assert.Equal(["WpdPortableDeviceApi.OpenDevice"], opens);

        var openDeviceCalls = CallsIn(typeof(WpdPortableDeviceApi).Assembly)
            .Where(call => call.Caller == "WpdPortableDeviceApi.OpenDevice")
            .Select(call => call.Target.Name);
        Assert.Contains(nameof(WpdPortableDeviceApi.CreateReadOnlyClientInfo), openDeviceCalls);
    }

    [Fact]
    public void The_client_information_asks_for_read_access_and_not_for_write()
    {
        Assert.Contains(WpdPortableDeviceApi.ReadOnlyAccess, entry => entry.Key.Equals(WpdConstants.ClientDesiredAccess) && entry.Value == WpdConstants.GenericRead);

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // The very object Open receives.
        var clientInfo = WpdPortableDeviceApi.CreateReadOnlyClientInfo();
        try
        {
            var values = (IPortableDeviceValues)clientInfo;
            var access = WpdConstants.ClientDesiredAccess;
            Assert.Equal(0, values.GetUnsignedIntegerValue(ref access, out var desired));
            Assert.Equal(WpdConstants.GenericRead, desired);
            Assert.Equal(0u, desired & WpdConstants.GenericWrite);
            Assert.Equal(0u, desired & WpdConstants.GenericAll);

            var name = WpdConstants.ClientName;
            Assert.Equal(0, values.GetStringValue(ref name, out var clientName));
            Assert.Equal("Pearl Photos", clientName);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(clientInfo);
        }
    }

    private static bool IsDeviceInterface(Type? type)
        => type is { IsInterface: true } && type.Name.StartsWith("IPortableDevice", StringComparison.Ordinal);

    private sealed record Call(string Caller, MethodBase Target);

    private static IEnumerable<Call> CallsIn(Assembly assembly)
    {
        foreach (var (method, il) in Bodies(assembly))
        {
            foreach (var (opCode, token) in Instructions(il))
            {
                if (opCode.OperandType != OperandType.InlineMethod)
                {
                    continue;
                }

                MethodBase? target;
                try
                {
                    target = method.Module.ResolveMethod(
                        token,
                        method.DeclaringType is { IsGenericType: true } owner ? owner.GetGenericArguments() : null,
                        method is MethodInfo { IsGenericMethod: true } generic ? generic.GetGenericArguments() : null);
                }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException or TypeLoadException or FileNotFoundException)
                {
                    continue;
                }

                if (target is not null)
                {
                    yield return new Call(CallerName(method), target);
                }
            }
        }
    }

    private static IEnumerable<(string Method, string Value)> StringsIn(Assembly assembly)
    {
        foreach (var (method, il) in Bodies(assembly))
        {
            foreach (var (opCode, token) in Instructions(il))
            {
                if (opCode == OpCodes.Ldstr)
                {
                    yield return (CallerName(method), method.Module.ResolveString(token));
                }
            }
        }
    }

    /// <summary>"Type.Method", with a compiler-made lambda or state machine named after the method it came from.</summary>
    private static string CallerName(MethodBase method)
    {
        var type = method.DeclaringType;
        while (type?.DeclaringType is not null && type.Name.Contains('<'))
        {
            var origin = type.Name.Length > 1 && type.Name[0] == '<' ? type.Name[1..type.Name.IndexOf('>')] : null;
            if (!string.IsNullOrEmpty(origin))
            {
                return $"{type.DeclaringType.Name}.{origin}";
            }

            type = type.DeclaringType;
        }

        return $"{type?.Name}.{method.Name}";
    }

    private static IEnumerable<(MethodBase Method, byte[] Il)> Bodies(Assembly assembly)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(type => type is not null).ToArray()!;
        }

        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in types)
        {
            foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
            {
                byte[]? il;
                try
                {
                    il = method.GetMethodBody()?.GetILAsByteArray();
                }
                catch (Exception ex) when (ex is InvalidOperationException or BadImageFormatException)
                {
                    il = null;
                }

                if (il is not null)
                {
                    yield return (method, il);
                }
            }
        }
    }

    private static readonly OpCode[] OneByte = new OpCode[0x100];
    private static readonly OpCode[] TwoByte = new OpCode[0x100];

    static IPhoneReadOnlyGuardTests()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is OpCode code)
            {
                var value = (ushort)code.Value;
                if (code.Size == 1)
                {
                    OneByte[value] = code;
                }
                else
                {
                    TwoByte[value & 0xFF] = code;
                }
            }
        }
    }

    /// <summary>Each instruction with its 4-byte token (0 for other operands).</summary>
    private static IEnumerable<(OpCode Code, int Token)> Instructions(byte[] il)
    {
        var position = 0;
        while (position < il.Length)
        {
            var code = il[position] == 0xFE ? TwoByte[il[++position]] : OneByte[il[position]];
            position++;
            var token = 0;
            switch (code.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    position += 1;
                    break;
                case OperandType.InlineVar:
                    position += 2;
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    position += 8;
                    break;
                case OperandType.InlineSwitch:
                    var count = BitConverter.ToInt32(il, position);
                    position += 4 + 4 * count;
                    break;
                default:
                    token = BitConverter.ToInt32(il, position);
                    position += 4;
                    break;
            }

            yield return (code, token);
        }
    }
}
