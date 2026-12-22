using System;
using System.Collections.Generic;
using TaskbarHero;
using TaskbarHero.UI;
using TS;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace TbhAutoSynth;

// Always-on dismisser for the startup Offline Rewards popup (UIManager.Ui_OfflineReward).
// Skips anything nested under EventBanner so ad/event links and banner-close controls
// are never clicked.
internal static class OfflineRewardDismiss
{
    const float PollIntervalSeconds = 1.0f;
    const float RetryDelaySeconds = 1.5f;
    const float SettleSeconds = 2.0f;

    static readonly string[] PreferredTokens =
    {
        "close", "ok", "confirm", "accept", "claim", "exit", "bg", "block",
    };

    static UI_OfflineReward _popup;
    static float _nextPollAt;
    static float _openSince = -1f;
    static bool _triedButton;
    static bool _triedBackdrop;
    static bool _triedDeactivate;
    static bool _gaveUp;

    internal static void Tick()
    {
        float now = Time.unscaledTime;
        if (now < _nextPollAt) return;
        _nextPollAt = now + PollIntervalSeconds;

        try
        {
            var popup = FindPopup();
            if (!IsOpen(popup))
            {
                if (_triedButton || _triedBackdrop || _triedDeactivate)
                    AutoSynthPlugin.Logger.LogInfo("offline rewards popup: closed");
                ResetState();
                return;
            }

            if (_gaveUp) return;

            if (_openSince < 0f)
            {
                _openSince = now;
                return;
            }
            if (now - _openSince < SettleSeconds) return;

            if (!_triedButton)
            {
                _triedButton = true;
                if (TryClickDismissButton(popup))
                {
                    _nextPollAt = now + RetryDelaySeconds;
                    return;
                }
            }

            if (!_triedBackdrop)
            {
                _triedBackdrop = true;
                if (TryClickBackdrop(popup))
                {
                    _nextPollAt = now + RetryDelaySeconds;
                    return;
                }
            }

            if (!_triedDeactivate)
            {
                _triedDeactivate = true;
                if (TryDeactivate(popup))
                {
                    _nextPollAt = now + RetryDelaySeconds;
                    return;
                }
            }

            AutoSynthPlugin.Logger.LogWarning(
                "offline rewards popup: stayed open after all dismiss attempts — " + DumpSummary(popup));
            _gaveUp = true;
        }
        catch (Exception e)
        {
            AutoSynthPlugin.Logger.LogWarning($"offline rewards dismiss failed: {e.Message}");
        }
    }

    static void ResetState()
    {
        _openSince = -1f;
        _triedButton = false;
        _triedBackdrop = false;
        _triedDeactivate = false;
        _gaveUp = false;
    }

    static UI_OfflineReward FindPopup()
    {
        if (_popup != null) return _popup;
        try
        {
            var um = Object.FindObjectOfType<UIManager>(true);
            if (um != null && um.Ui_OfflineReward != null)
            {
                _popup = um.Ui_OfflineReward;
                return _popup;
            }
        }
        catch { }
        try { _popup = Object.FindObjectOfType<UI_OfflineReward>(true); }
        catch { _popup = null; }
        return _popup;
    }

    static bool IsOpen(UI_OfflineReward popup)
    {
        if (popup == null || !popup.gameObject.activeInHierarchy) return false;
        try
        {
            var cg = popup.m_parentCanvasGroup;
            if (cg != null && cg.alpha <= 0.01f && !cg.blocksRaycasts) return false;
        }
        catch { }
        return true;
    }

    static bool IsUnderBanner(Transform t, EventBanner banner)
        => banner != null && t != null && (t == banner.transform || t.IsChildOf(banner.transform));

    static List<Button> CollectButtons(UI_OfflineReward popup)
    {
        var result = new List<Button>();
        var seen = new HashSet<IntPtr>();
        var banner = SafeBanner(popup);

        void AddFrom(GameObject root)
        {
            if (root == null || !root.activeInHierarchy) return;
            var buttons = root.GetComponentsInChildren<Button>(false);
            if (buttons == null) return;
            for (int i = 0; i < buttons.Length; i++)
            {
                var btn = buttons[i];
                if (btn == null || !btn.gameObject.activeInHierarchy || !btn.interactable) continue;
                if (IsUnderBanner(btn.transform, banner)) continue;
                if (seen.Add(btn.Pointer)) result.Add(btn);
            }
        }

        AddFrom(popup.gameObject);
        AddFrom(SafeBlockBg(popup));
        return result;
    }

    static bool MatchesPreferred(Button btn)
    {
        if (btn == null) return false;
        string name = (btn.gameObject.name ?? "").ToLowerInvariant();
        foreach (var tok in PreferredTokens)
            if (name.Contains(tok)) return true;

        try
        {
            var texts = btn.GetComponentsInChildren<TMPro.TMP_Text>(false);
            if (texts != null)
            {
                for (int i = 0; i < texts.Length; i++)
                {
                    string value = texts[i] != null ? texts[i].text : null;
                    if (string.IsNullOrEmpty(value)) continue;
                    string lower = value.ToLowerInvariant();
                    foreach (var tok in PreferredTokens)
                        if (lower.Contains(tok)) return true;
                }
            }
        }
        catch { }
        return false;
    }

    static ButtonBase FindWrapperButtonBase(UI_OfflineReward popup, Button target, EventBanner banner)
    {
        try
        {
            ButtonBase Check(GameObject root)
            {
                if (root == null || !root.activeInHierarchy) return null;
                var bases = root.GetComponentsInChildren<ButtonBase>(false);
                if (bases == null) return null;
                for (int i = 0; i < bases.Length; i++)
                {
                    var bb = bases[i];
                    if (bb == null || !bb.gameObject.activeInHierarchy) continue;
                    if (IsUnderBanner(bb.transform, banner)) continue;
                    try
                    {
                        var inner = GameInterop.InnerButton(bb);
                        if (inner != null && inner.Pointer == target.Pointer) return bb;
                    }
                    catch { }
                }
                return null;
            }

            var found = Check(popup.gameObject);
            return found != null ? found : Check(SafeBlockBg(popup));
        }
        catch { return null; }
    }

    static bool TryClickDismissButton(UI_OfflineReward popup)
    {
        var candidates = CollectButtons(popup);
        if (candidates.Count == 0) return false;

        Button chosen = null;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (MatchesPreferred(candidates[i]))
            {
                chosen = candidates[i];
                break;
            }
        }
        if (chosen == null) chosen = candidates[0];

        var banner = SafeBanner(popup);
        var wrapper = FindWrapperButtonBase(popup, chosen, banner);
        string label = $"offline rewards ({chosen.gameObject.name})";
        if (wrapper != null)
        {
            GameInterop.Click(wrapper, label, true);
            return true;
        }
        return GameInterop.ClickButton(chosen, label, true);
    }

    static bool TryClickBackdrop(UI_OfflineReward popup)
    {
        var bg = SafeBlockBg(popup);
        if (bg == null || !bg.activeInHierarchy) return false;
        var es = EventSystem.current;
        if (es == null) return false;
        var ped = new PointerEventData(es)
        {
            button = PointerEventData.InputButton.Left,
            clickCount = 1,
        };
        ExecuteEvents.Execute(bg, ped, ExecuteEvents.pointerClickHandler);
        AutoSynthPlugin.Logger.LogInfo("offline rewards popup: sent pointer click to m_blockBG");
        return true;
    }

    static bool TryDeactivate(UI_OfflineReward popup)
    {
        popup.gameObject.SetActive(false);
        var bg = SafeBlockBg(popup);
        if (bg != null && bg.activeSelf) bg.SetActive(false);
        AutoSynthPlugin.Logger.LogInfo("offline rewards popup: closed via SetActive(false) fallback");
        return true;
    }

    static GameObject SafeBlockBg(UI_OfflineReward popup)
    {
        try { return popup != null ? popup.m_blockBG : null; }
        catch { return null; }
    }

    static EventBanner SafeBanner(UI_OfflineReward popup)
    {
        try { return popup != null ? popup.m_eventBanner : null; }
        catch { return null; }
    }

    static string DumpSummary(UI_OfflineReward popup)
    {
        if (popup == null) return "popup=null";
        var bg = SafeBlockBg(popup);
        var banner = SafeBanner(popup);
        var parts = new List<string>();
        try
        {
            var buttons = popup.GetComponentsInChildren<Button>(true);
            if (buttons != null)
            {
                for (int i = 0; i < buttons.Length; i++)
                {
                    var b = buttons[i];
                    if (b == null) continue;
                    parts.Add($"{b.gameObject.name}[active={b.gameObject.activeInHierarchy},int={b.interactable},banner={IsUnderBanner(b.transform, banner)}]");
                }
            }
        }
        catch { }
        return $"open={IsOpen(popup)} active={popup.gameObject.activeInHierarchy} " +
               $"bgActive={(bg != null && bg.activeInHierarchy)} " +
               $"bannerActive={(banner != null && banner.gameObject.activeInHierarchy)} " +
               $"buttons=[{string.Join(", ", parts)}]";
    }

    internal static void Dump()
    {
        try
        {
            var popup = FindPopup();
            AutoSynthPlugin.Logger.LogInfo($"dump: offlineRewards {DumpSummary(popup)}");
        }
        catch (Exception e)
        {
            AutoSynthPlugin.Logger.LogWarning($"dump offline rewards failed: {e.Message}");
        }
    }
}
