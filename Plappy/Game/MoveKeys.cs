using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace Plappy.Game;

/// <summary>
/// The player's movement input and the game's shared count of movement locks. Updated from the framework thread.
/// </summary>
internal sealed unsafe class MoveKeys : IDisposable
{
    // The local move controller's lock count is directly after the float loaded here.
    private const string MoveController = "F3 0F 10 05 ?? ?? ?? ?? 0F 2E C7";
    // The movement controller asks for this input to jump with either keyboard or controller.
    private const InputCode Jump = (InputCode)0x6f;
    private const float Stick = .5f;
    private delegate byte InputStatus(InputManager* input, InputCode code);

    private readonly IGamepadState gamepad;
    private readonly int* locks;
    private readonly Hook<InputStatus>? jump;
    private readonly Lock gate = new();
    private volatile bool locked;
    private bool disposed;

    public MoveKeys(IGamepadState gamepad, ISigScanner scanner, IGameInteropProvider interop, IPluginLog log)
    {
        this.gamepad = gamepad;
        if (scanner.TryGetStaticAddressFromSig(MoveController, out var adjacent))
        {
            var address = adjacent + sizeof(float);
            var liveData = scanner.Module.BaseAddress + (nint)scanner.DataSectionOffset;
            if (address % sizeof(int) == 0 && address >= liveData &&
                address <= liveData + scanner.DataSectionSize - sizeof(int))
                locks = (int*)address;
        }
        if (locks == null)
        {
            log.Warning("Plappy couldn't find the game's movement lock.");
            return;
        }
        try
        {
            jump = interop.HookFromAddress<InputStatus>(InputManager.Addresses.GetInputStatus.Value, CheckInput);
            jump.Enable();
        }
        catch (Exception e)
        {
            jump?.Dispose();
            jump = null;
            log.Warning(e, "Plappy couldn't hook the game's jump input. Movement lock is unavailable.");
        }
    }

    public bool CanLock => locks != null && jump != null;
    public bool Locked => locked;

    private byte CheckInput(InputManager* input, InputCode code) =>
        code == Jump && Locked ? (byte)0 : jump!.Original(input, code);

    /// <summary>Take or release just Plappy's share of the count.</summary>
    public void SetLock(bool on)
    {
        lock (gate)
        {
            if (!CanLock || disposed || Locked == on)
                return;
            if (on)
                Interlocked.Increment(ref *locks);
            else if (*locks > 0)
                Interlocked.Decrement(ref *locks);
            locked = on;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            SetLock(false);
            disposed = true;
        }
        jump?.Dispose();
    }

    /// <summary>A held animation already keeps the player in place, so position alone can't tell when the player wants to move.</summary>
    public bool Pressed
    {
        get
        {
            if (Locked)
                return false;
            var input = UIInputData.Instance();
            var module = RaptureAtkModule.Instance();
            if (input == null || module == null || module->AtkModule.IsTextInputActive() || ImGui.GetIO().WantTextInput)
                return false;
            for (var id = InputId.MOVE_FORE; id <= InputId.MOVE_AND_STEER; id++)
                if (input->IsInputIdDown(id))
                    return true;
            return input->IsInputIdDown(InputId.JUMP) || gamepad.LeftStick.Length() > Stick;
        }
    }
}
