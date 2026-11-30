using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using SosOnline.Game;
using UnityEngine;

namespace SosOnline.UI;

/// <summary>
/// Online → Load Game: the game's own Load Game screen (<see cref="SaveSelectionScreen"/> in its LoadGame mode, copy
/// and erase off), so the host picks the save with the game's slots, details, party and autosave choice. The game
/// would load the chosen save: on our screen <see cref="SaveSelectionScreen.LoadSaveFile"/> hands the slot to the
/// session instead, which starts co-op from it on every PC.
/// </summary>
internal static class OnlineSaveScreen
{
    private static SaveSelectionScreen _screen;
    private static Action<int, bool> _onChosen;
    private static Action<bool> _onClosed;
    private static bool _chosen;
    private static IntPtr _params;

    public static bool IsOpen { get; private set; }

    /// <summary>Test harness: the open screen.</summary>
    internal static SaveSelectionScreen Screen => IsOpen ? _screen : null;

    /// <param name="onChosen">The slot index and whether it is the autosave.</param>
    /// <param name="onClosed">The screen is gone: true when a save was chosen.</param>
    public static bool Show(Action<int, bool> onChosen, Action<bool> onClosed)
    {
        var ui = Manager<UIManager>.instance;
        if (ui == null || IsOpen) return false;
        try
        {
            var p = new SaveSelectionScreenParams
            {
                screenMode = SaveSelectionScreen.SaveSelectionScreenMode.LoadGame,
                allowCopy = false,
                allowErase = false,
                allowAutosaveSelection = true,
                restrictToGameTypes = false,
                selectedSlotIndex = LastSlot(),
            };
            try { p.currentUser = Manager<global::InputManager>.instance?.FirstPlayer; } catch { }
            _params = p.Pointer;
            IsOpen = true;
            _chosen = false;
            _screen = null;
            _onChosen = onChosen;
            _onClosed = onClosed;
            Action<View> done = view =>
            {
                _screen = view?.TryCast<SaveSelectionScreen>();
                if (_screen == null) { Plugin.Log.LogWarning("[menu] save screen didn't open"); Closed(); return; }
                var opened = _screen;
                // As the title screen does: the screen is gone once its out transition is done (Back pools it). A pooled
                // view keeps its handlers: only this opening's screen may close this opening.
                _screen.add_onOutDone((Action<View>)(v => { if (_screen != null && v != null && v.Pointer == opened.Pointer) Closed(); }));
                Plugin.Log.LogInfo("[menu] save screen open");
            };
            ui.InstantiateViewAsync(Il2CppType.Of<SaveSelectionScreen>(), EScreenLayers.PROMPT, p.Cast<IViewParams>(), true,
                AnimatorUpdateMode.UnscaledTime, done);
            return true;
        }
        catch (Exception e)
        {
            IsOpen = false;
            Plugin.Log.LogError($"[menu] save screen failed: {e}");
            return false;
        }
    }

    /// <summary>Closes the screen as its Back would (co-op stopped under it, tests): it is gone once its out transition ends.</summary>
    public static void Close()
    {
        if (!IsOpen) return;
        if (_screen == null) { Closed(); return; }
        Dismiss(_screen, true);
    }

    /// <summary>What the game does with the screen once a save is loaded (<see cref="SaveSelectionScreen.LoadSaveFile"/>).</summary>
    /// <param name="transitionOut">Its slide out (Back); none once a save is chosen, so it isn't still on screen, and
    /// counted as a menu in use, when co-op starts.</param>
    private static void Dismiss(SaveSelectionScreen screen, bool transitionOut)
    {
        // With no slide out, its button prompts (Back) would stay on screen: cleared first, as the game does when it
        // loads a save. The slide out (Back) takes them away itself.
        if (!transitionOut)
            try
            {
                var prompts = Manager<UIManager>.instance?.GetView(Il2CppType.Of<CoachmarkScreen>())?.TryCast<CoachmarkScreen>();
                prompts?.ClearContext(screen.screenContextHandle);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[menu] save screen prompts: {e.Message}"); }
        try { screen.Deactivate(); } catch (Exception e) { Plugin.Log.LogWarning($"[menu] save screen deactivate: {e.Message}"); }
        try { Manager<UIManager>.instance?.PoolScreen(screen, transitionOut); }
        catch (Exception e) { Plugin.Log.LogWarning($"[menu] save screen close: {e.Message}"); Closed(); }
    }

    /// <summary>Every frame while open: a screen that went away without its out transition (pooled at once) is closed too.</summary>
    public static void Tick()
    {
        if (!IsOpen || _screen == null) return;
        bool gone;
        try { gone = !_screen.gameObject.activeInHierarchy; } catch { gone = true; }
        if (gone) Closed();
    }

    /// <summary>Test harness: the game's click on the n-th slot (its question, or the autosave choice, may follow).</summary>
    internal static void ClickSlotForTest(int n)
    {
        try { _screen?.saveSlotsUI[n].OnSaveSlotClick(); } catch (Exception e) { Plugin.Log.LogWarning($"[test] slot click: {e.Message}"); }
    }

    /// <summary>Test harness: load the n-th slot, as the game does once its question is answered.</summary>
    internal static void ChooseSlotForTest(int n)
    {
        try { var s = _screen; s?.LoadSaveFile(s.saveSlotsUI[n]); } catch (Exception e) { Plugin.Log.LogWarning($"[test] slot choice: {e.Message}"); }
    }

    /// <summary>Test harness: the autosave entry of the game's "A more recent autosave exists." choice, when it shows.</summary>
    internal static bool ChooseAutosaveForTest()
    {
        try
        {
            var auto = _screen?.choicePanel?.AutoSaveSlotUI;
            if (auto == null || !auto.gameObject.activeInHierarchy) return false;
            _screen.LoadSaveFile(auto);
            return true;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[test] autosave choice: {e.Message}"); return false; }
    }

    /// <summary>The slot the game would select: the last one played, else the first.</summary>
    private static int LastSlot()
    {
        try { return GameBridge.Saves?.GetMostRecentOrLastSelectedSaveSlot(true)?.slotIndex ?? 0; }
        catch { return 0; }
    }

    private static void Closed()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _screen = null;
        var closed = _onClosed;
        _onClosed = null;
        _onChosen = null;
        Plugin.Log.LogInfo($"[menu] save screen closed{(_chosen ? " (save chosen)" : "")}");
        try { closed?.Invoke(_chosen); } catch (Exception e) { Plugin.Log.LogError($"[menu] {e}"); }
    }

    private static bool Ours(SaveSelectionScreen s) =>
        IsOpen && _screen != null && s != null && s.Pointer == _screen.Pointer;

    /// <summary>What the screen is opened with, ours or the game's (logged once per open). Read before Init: the game
    /// puts the parameters back in its pool, with their defaults, during it.</summary>
    [HarmonyPatch(typeof(SaveSelectionScreen), nameof(SaveSelectionScreen.Init))]
    private static class P_Init
    {
        private static void Prefix(SaveSelectionScreen __instance, IViewParams screenParams)
        {
            if (!NativeCode.Is<SaveSelectionScreen>(__instance)) return;
            try
            {
                var p = screenParams?.TryCast<SaveSelectionScreenParams>();
                Plugin.Log.LogInfo(p == null ? "[menu] save screen init: no params" :
                    $"[menu] save screen init: mode={p.screenMode} slot={p.selectedSlotIndex} copy={p.allowCopy} erase={p.allowErase} auto={p.allowAutosaveSelection} restrict={p.restrictToGameTypes} layer={__instance.layer} ours={p.Pointer == _params}");
            }
            catch { }
        }
    }

    /// <summary>The game is about to load the chosen save: on our screen, the session starts from it instead.</summary>
    [HarmonyPatch(typeof(SaveSelectionScreen), nameof(SaveSelectionScreen.LoadSaveFile))]
    private static class P_LoadSaveFile
    {
        private static bool Prefix(SaveSelectionScreen __instance, SaveSlotUI saveSlotUI)
        {
            if (!NativeCode.Is<SaveSelectionScreen>(__instance)) return true;
            Plugin.Log.LogInfo($"[menu] save screen load: f{Time.frameCount} t{Time.realtimeSinceStartupAsDouble:F3} ours={Ours(__instance)}");
            if (!Ours(__instance)) return true;
            try
            {
                // The game's own sound for a loaded save, which it plays first.
                try { __instance.loadSaveFileSFX?.Post(__instance.gameObject); }
                catch (Exception e) { Plugin.Log.LogWarning($"[menu] save screen sound: {e.Message}"); }
                var slot = saveSlotUI?.SaveSlot;
                var saves = GameBridge.Saves;
                if (slot == null || saves == null) { Plugin.Log.LogWarning("[menu] save screen: no slot"); return false; }
                int index = slot.slotIndex;
                var autoSlot = saves.GetAutoSaveSlot(index);
                bool auto = autoSlot != null && autoSlot.Pointer == slot.Pointer;
                Plugin.Log.LogInfo($"[menu] save screen: slot {index} auto={auto} chosen");
                _chosen = true;
                var chosen = _onChosen;
                Dismiss(__instance, false);
                Closed();
                chosen?.Invoke(index, auto);
            }
            catch (Exception e) { Plugin.Log.LogError($"[menu] save screen choice: {e}"); }
            return false;
        }
    }

    /// <summary>Every level load the game is asked for, with what it is given (to compare the co-op start with the game's own).</summary>
    [HarmonyPatch(typeof(LevelManager), nameof(LevelManager.LoadLevel))]
    private static class P_LoadLevel
    {
        private static void Prefix(LevelManager __instance, LevelLoading levelLoading)
        {
            if (!NativeCode.Is<LevelManager>(__instance)) return;
            string F(Func<object> get) { try { return get()?.ToString() ?? "-"; } catch { return "?"; } }
            var init = F(() => levelLoading.initializerParams) == "-" ? null : levelLoading.initializerParams?.TryCast<GameplayLevelInitializerParams>();
            Plugin.Log.LogInfo($"[load] LoadLevel f{Time.frameCount} t{Time.realtimeSinceStartupAsDouble:F3} level={F(() => levelLoading.levelToLoad.levelDefinitionGuid)} transition={levelLoading.showTransition} type={F(() => levelLoading.transitionType.Name)} remove={levelLoading.removeTransitionWhenDone}" +
                (init == null ? " init=-" :
                    $" savepoint={F(() => init.SavepointId)} boat={F(() => init.isBoat)} orient={F(() => init.playerOrientation)} spawnSet={F(() => init.spawnPositionSet)} spawn={F(() => init.spawnPosition)} entrance={F(() => init.levelEntrance)} saveOnInit={F(() => init.saveOnInitialization)} action={F(() => init.initializationAction != null)}"));
        }
    }
}
