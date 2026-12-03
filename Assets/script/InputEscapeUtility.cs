using UnityEngine;

/// <summary>Lets UI overlays, chat, and gameplay claim one Escape press in a frame.</summary>
public static class InputEscapeUtility
{
    private static int cachedFrame = -1;
    private static bool cachedPressed;
    private static int consumedFrame = -1;

    private static bool IsEscapePressedThisFrame()
    {
        int frame = Time.frameCount;
        if (cachedFrame == frame)
            return cachedPressed;

        cachedFrame = frame;
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        var keyboard = UnityEngine.InputSystem.Keyboard.current;
        cachedPressed = keyboard != null && keyboard.escapeKey.wasPressedThisFrame;
#elif ENABLE_INPUT_SYSTEM
        var keyboard = UnityEngine.InputSystem.Keyboard.current;
        bool newInputPressed = keyboard != null && keyboard.escapeKey.wasPressedThisFrame;
        cachedPressed = newInputPressed || Input.GetKeyDown(KeyCode.Escape);
#else
        cachedPressed = Input.GetKeyDown(KeyCode.Escape);
#endif
        return cachedPressed;
    }

    public static bool PeekPressedThisFrame()
    {
        int frame = Time.frameCount;
        return IsEscapePressedThisFrame() && consumedFrame != frame;
    }

    public static bool TryConsume()
    {
        if (!PeekPressedThisFrame())
            return false;

        consumedFrame = Time.frameCount;
        return true;
    }

    public static void Consume()
    {
        if (IsEscapePressedThisFrame())
            consumedFrame = Time.frameCount;
    }

    public static void ResetFrameConsumption()
    {
        if (consumedFrame == Time.frameCount)
            consumedFrame = -1;
    }
}