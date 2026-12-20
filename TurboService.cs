using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MeuFPS;

internal record PowerPlan(Guid Id, string Name);
internal record TurboOptions(bool CloseApps = false, bool Light = true, bool Reopen = false,
    string Favorites = "Discord, Steam, chrome, msedge, firefox, brave, opera", Guid Plan = default)
{
    internal bool Keep(ProcessSnapshot p) => !CloseApps || !p.CanTerminate || p.ExecutablePath == null ||
        Favorites.Split([',',';','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(x => Path.GetFileNameWithoutExtension(x).Equals(p.Name, StringComparison.OrdinalIgnoreCase) ||
                      x.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
}
internal record TurboJournal(Guid Original, Guid Applied);
internal interface IPowerPlans
{
    Guid Active();
    PowerPlan[] Plans();
    void Apply(Guid id);
}

internal sealed class WindowsPlans : IPowerPlans
{
    [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme,
        IntPtr subgroup, uint access, uint index, out Guid value, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, in Guid scheme,
        IntPtr subgroup, IntPtr setting, byte[] buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, in Guid scheme);
    public Guid Active() => AnalysisNative.ActivePlan();
    public PowerPlan[] Plans()
    {
        var list = new List<PowerPlan>();
        for (uint i = 0; i < 128; i++)
        {
            uint size = 16;
            if (PowerEnumerate(0, 0, 0, 16, i, out var id, ref size) != 0) break;
            byte[] buffer = new byte[1024];
            size = (uint)buffer.Length;
            if (PowerReadFriendlyName(0, id, 0, 0, buffer, ref size) == 0)
                list.Add(new(id, Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0')));
        }
        return list.ToArray();
    }
    public void Apply(Guid id)
    {
        if (!Plans().Any(p => p.Id == id) || PowerSetActiveScheme(0, id) != 0 || Active() != id)
            throw new InvalidOperationException("O Windows não confirmou o plano selecionado.");
    }
}

internal static class LocalState
{
    internal static T? Load<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new InvalidDataException() : null;
    internal static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var output = File.Create(temp))
        {
            JsonSerializer.Serialize(output, value);
            output.Flush(true);
        }
        File.Move(temp, path, true);
    }
}

internal sealed class TurboService(string root, IPowerPlans plans)
{
    private readonly string _journal = Path.Combine(root, "turbo-session.json");
    internal bool Pending => File.Exists(_journal);
    internal bool Light { get; private set; }
    internal bool Active { get; private set; }
    internal string Activate(TurboOptions options, Guid original)
    {
        if (Pending || Active) throw new InvalidOperationException("Restaure a sessão anterior.");
        var change = options.Plan != Guid.Empty && options.Plan != original;
        if (change && (original == Guid.Empty || plans.Active() != original ||
            !plans.Plans().Any(p => p.Id == options.Plan)))
            throw new InvalidOperationException("Plano indisponível ou alterado. Revise a seleção.");
        LocalState.Save(_journal, new TurboJournal(original, change ? options.Plan : Guid.Empty));
        if (change) plans.Apply(options.Plan);
        Active = true;
        Light = options.Light;
        return (change ? "Plano alterado" : "Plano mantido") + (Light ? " · consumo reduzido" : "");
    }
    internal string Restore()
    {
        Light = Active = false;
        var state = LocalState.Load<TurboJournal>(_journal);
        if (state == null) return "Sem alteração pendente.";
        var message = "Consumo normal retomado.";
        if (state.Applied != Guid.Empty)
        {
            var current = plans.Active();
            if (current == Guid.Empty) throw new InvalidOperationException("Plano atual indisponível. Tente restaurar novamente.");
            if (current == state.Applied)
            {
                plans.Apply(state.Original);
                message += " Plano original restaurado.";
            }
            else message += " Plano atual preservado.";
        }
        File.Delete(_journal);
        return message;
    }
}
