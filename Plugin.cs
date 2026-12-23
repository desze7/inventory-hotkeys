using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT.UI;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

// hi! :3

namespace desze.InventoryHotkeys
{
    [BepInPlugin("com.desze.invhotkeys", "desze ⁺ ₊ ˚.⋆ Inventory Hotkeys", "2.1.1")]
    public class Plugin : BasePlugin
    {
        internal static ManualLogSource Logger;
        internal static ConfigEntry<bool> EnableInMainMenu;
        internal static ConfigEntry<bool> SaveLogs;
        internal static ConfigEntry<KeyCode> NextTab;
        internal static ConfigEntry<KeyCode> PreviousTab;
        internal static ConfigEntry<KeyCode> NextSubTab;
        internal static ConfigEntry<KeyCode> PreviousSubTab;
        internal static readonly Dictionary<EInventoryTab, ConfigEntry<KeyCode>> JumpKeys =
            new Dictionary<EInventoryTab, ConfigEntry<KeyCode>>();

        private static readonly Dictionary<string, KeyCode> JumpDefaults = new Dictionary<string, KeyCode>
        {
            ["Overall"] = KeyCode.C,
            ["Gear"] = KeyCode.G,
            ["Health"] = KeyCode.R,
            ["Map"] = KeyCode.M,
            ["Quests"] = KeyCode.T,
        };

        private static readonly Dictionary<string, int> JumpOrders = new Dictionary<string, int>
        {
            ["Overall"] = 9,
            ["Gear"] = 8,
            ["Health"] = 7,
            ["Customization"] = 6,
            ["Skills"] = 5,
            ["Map"] = 4,
            ["Tasks"] = 3,
            ["Achievements"] = 2,
            ["Prestige"] = 1,
        };

        internal class ConfigurationManagerAttributes
        {
            public int? Order;
        }

        public override void Load()
        {
            Logger = Log;

            EnableInMainMenu = Config.Bind("General", "Enable in the main menu", true,
                "Untick to disable the hotkeys while in the main menu. They will still work in raid.");

            SaveLogs = Config.Bind("General", "Save logs", false,
                "Enable to write logs about this mod. Keep it off unless you have a reason not to.");

            NextTab = Config.Bind("Hotkeys", "Next tab", KeyCode.E,
                new ConfigDescription("Move to the next inventory tab.", null,
                    new ConfigurationManagerAttributes { Order = 4 }));

            PreviousTab = Config.Bind("Hotkeys", "Previous tab", KeyCode.Q,
                new ConfigDescription("Move to the previous inventory tab.", null,
                    new ConfigurationManagerAttributes { Order = 3}));

            NextSubTab = Config.Bind("Hotkeys", "Next sub tab", KeyCode.D,
                new ConfigDescription("Move to the next sub tab inside the Tasks tab (Story, Side, Operational).", null,
                    new ConfigurationManagerAttributes { Order = 2}));

            PreviousSubTab = Config.Bind("Hotkeys", "Previous sub tab", KeyCode.A,
                new ConfigDescription("Move to the previous sub tab inside the Task tab (Story, Side, Operational).", null,
                    new ConfigurationManagerAttributes { Order = 1}));

            foreach (EInventoryTab tab in Enum.GetValues(typeof(EInventoryTab)))
            {
                string name = tab.ToString();
                if (name == "Unchanged")
                    continue;

                JumpDefaults.TryGetValue(name, out KeyCode key);
                string label = name == "Notes" || name == "Quests" ? "Tasks" : name;
                JumpOrders.TryGetValue(label, out int order);

                JumpKeys[tab] = Config.Bind("Jump to tab", label + " Tab", key,
                    new ConfigDescription($"Jump straight to the {label} tab. Set to None to disable.", null,
                        new ConfigurationManagerAttributes { Order = order }));
            }

            ClassInjector.RegisterTypeInIl2Cpp<Runner>();

            var go = new GameObject("desze.InventoryHotkeys");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<Runner>();

            LogInfo("[desze] Inventory Hotkeys loaded.");
        }

        internal static void LogInfo(object data)
        {
            if (SaveLogs != null && SaveLogs.Value)
                Logger.LogInfo(data);
        }

        internal static void LogWarning(object data)
        {
            if (SaveLogs != null && SaveLogs.Value)
                Logger.LogWarning(data);
        }

        internal static void LogError(object data)
        {
            if (SaveLogs != null && SaveLogs.Value)
                Logger.LogError(data);
        }
    }

    internal sealed class TabAccess
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private const string SubTabGroup = "TasksPart/QuestTypeGroup";

        private sealed class Shape
        {
            public PropertyInfo Tabs;
            public PropertyInfo Index;
            public MethodInfo Show;
            public MethodInfo TryHide;
        }

        private PropertyInfo _controller;
        private Shape _shape;
        private PropertyInfo _dictionary;
        private MethodInfo _tryGetValue;
        private PropertyInfo _interactable;
        private bool _noController;
        private bool _noDictionary;
        private bool _noSubTabs;
        private bool _searchedInteractable;
        private readonly HashSet<string> _logged = new HashSet<string>();

        public void Cycle(InventoryScreen screen, int direction)
        {
            object controller = GetController(screen);
            if (controller != null)
                CycleTabs(controller, _shape, direction);
        }

        public void CycleSub(InventoryScreen screen, int direction)
        {
            if (_noSubTabs)
                return;

            var tasks = screen.GetComponentInChildren<TasksScreen>(false);
            if (tasks == null)
                return;

            Transform group = tasks.transform.Find(SubTabGroup);
            if (group == null)
            {
                _noSubTabs = true;
                Plugin.LogWarning($"Could not find '{SubTabGroup}' under the Tasks panel, the sub tab hotkeys are disabled.");
                return;
            }

            var toggles = new List<UnityEngine.UI.Toggle>();
            foreach (var toggle in group.GetComponentsInChildren<UnityEngine.UI.Toggle>(false))
                toggles.Add(toggle);

            if (toggles.Count < 2)
                return;

            toggles.Sort((a, b) => a.transform.position.x.CompareTo(b.transform.position.x));

            int current = toggles.FindIndex(t => t.isOn);
            int start = current >= 0 ? current : (direction > 0 ? -1 : toggles.Count);
            int steps = current >= 0 ? toggles.Count - 1 : toggles.Count;

            for (int step = 1; step <= steps; step++)
            {
                var next = toggles[((start + direction * step) % toggles.Count + toggles.Count) % toggles.Count];
                if (!next.interactable)
                    continue;

                next.isOn = true;
                foreach (var other in toggles)
                {
                    if (other != next && other.isOn)
                        other.isOn = false;
                }

                return;
            }
        }

        public void Jump(InventoryScreen screen, EInventoryTab tab)
        {
            object controller = GetController(screen);
            if (controller == null)
                return;

            Tab target = Lookup(screen, tab);
            if (target != null && IsAvailable(target))
                Select(controller, _shape, target);
        }

        private void CycleTabs(object controller, Shape shape, int direction)
        {
            var tabs = shape.Tabs.GetValue(controller) as Il2CppReferenceArray<Tab>;
            if (tabs == null || tabs.Length == 0)
                return;

            int current = (int)shape.Index.GetValue(controller);
            if (current < 0)
                return;

            for (int step = 1; step < tabs.Length; step++)
            {
                Tab next = tabs[((current + direction * step) % tabs.Length + tabs.Length) % tabs.Length];
                if (!IsAvailable(next))
                    continue;

                Select(controller, shape, next);
                return;
            }
        }

        private static void Select(object controller, Shape shape, Tab tab)
        {
            shape.TryHide.Invoke(controller, null);
            shape.Show.Invoke(controller, new object[] { tab, true });
        }

        // tabs are unavailable when they're hidden or grayed out
        // in-raid that's the Customization (hidden) and Prestige (grayed out) tabs
        private bool IsAvailable(Tab tab)
        {
            string reason = null;

            if (!tab.gameObject.activeInHierarchy)
                reason = "it is hidden";
            else if (!IsInteractable(tab))
                reason = "it is greyed out";

            if (reason == null)
                return true;

            if (_logged.Add(tab.name + reason))
                Plugin.LogInfo($"Skipping the {tab.name} tab: {reason}.");
            return false;
        }

        private bool IsInteractable(Tab tab)
        {
            if (!_searchedInteractable)
            {
                _searchedInteractable = true;
                _interactable = Array.Find(typeof(Tab).GetProperties(Flags),
                    p => p.PropertyType == typeof(bool) &&
                         string.Equals(p.Name, "Interactable", StringComparison.OrdinalIgnoreCase));
            }

            if (_interactable != null && !(bool)_interactable.GetValue(tab))
                return false;

            var selectable = tab.GetComponent<UnityEngine.UI.Selectable>();
            if (selectable != null && !selectable.interactable)
                return false;

            var group = tab.GetComponent<CanvasGroup>();
            return group == null || group.interactable;
        }

        private object GetController(InventoryScreen screen)
        {
            if (_controller == null && !FindController(screen))
                return null;

            return _controller.GetValue(screen);
        }

        private bool FindController(InventoryScreen screen)
        {
            if (_noController)
                return false;

            foreach (PropertyInfo candidate in screen.GetType().GetProperties(Flags))
            {
                Shape shape = BuildShape(candidate.PropertyType);
                if (shape == null)
                    continue;

                _controller = candidate;
                _shape = shape;
                Plugin.LogInfo($"Found the tab controller: {candidate.Name} ({candidate.PropertyType.Name}).");
                return true;
            }

            _noController = true;
            Plugin.LogError("Could not find the tab controller on InventoryScreen, the hotkeys are disabled.");
            return false;
        }

        private static Shape BuildShape(Type type)
        {
            if (type.IsValueType || type == typeof(string))
                return null;

            PropertyInfo tabs = null;
            PropertyInfo index = null;
            foreach (PropertyInfo p in type.GetProperties(Flags))
            {
                if (p.PropertyType == typeof(Il2CppReferenceArray<Tab>))
                    tabs = p;
                else if (p.Name == "SelectedTabIndex" && p.PropertyType == typeof(int))
                    index = p;
            }

            if (tabs == null)
                return null;

            MethodInfo show = null;
            MethodInfo tryHide = null;
            foreach (MethodInfo m in type.GetMethods(Flags))
            {
                ParameterInfo[] args = m.GetParameters();

                if (m.Name == "Show" && args.Length == 2 &&
                    args[0].ParameterType == typeof(Tab) && args[1].ParameterType == typeof(bool))
                    show = m;
                else if (m.Name == "TryHide" && args.Length == 0)
                    tryHide = m;
            }

            if (index == null || show == null || tryHide == null)
            {
                Plugin.LogWarning($"{type.Name} has a Tab array but is missing: " +
                    (index == null ? "SelectedTabIndex " : "") +
                    (show == null ? "Show(Tab, bool) " : "") +
                    (tryHide == null ? "TryHide() " : ""));
                return null;
            }

            return new Shape { Tabs = tabs, Index = index, Show = show, TryHide = tryHide };
        }

        private Tab Lookup(InventoryScreen screen, EInventoryTab tab)
        {
            if (_dictionary == null && !FindDictionary(screen))
                return null;

            object dictionary = _dictionary.GetValue(screen);
            if (dictionary == null)
                return null;

            object[] args = { tab, null };
            return (bool)_tryGetValue.Invoke(dictionary, args) ? args[1] as Tab : null;
        }

        private bool FindDictionary(InventoryScreen screen)
        {
            if (_noDictionary)
                return false;

            foreach (PropertyInfo p in screen.GetType().GetProperties(Flags))
            {
                Type type = p.PropertyType;
                if (!type.IsGenericType)
                    continue;

                Type[] args = type.GetGenericArguments();
                if (args.Length != 2 || args[0] != typeof(EInventoryTab) || args[1] != typeof(Tab))
                    continue;

                MethodInfo tryGetValue = Array.Find(type.GetMethods(Flags),
                    m => m.Name == "TryGetValue" && m.GetParameters().Length == 2);
                if (tryGetValue == null)
                    continue;

                _dictionary = p;
                _tryGetValue = tryGetValue;
                return true;
            }

            _noDictionary = true;
            Plugin.LogWarning("Could not find the tab dictionary on InventoryScreen, the jump hotkeys are disabled.");
            return false;
        }
    }

    public class Runner : MonoBehaviour
    {
        private const string MenuSceneName = "MenuUIScene";

        private static readonly TabAccess Tabs = new TabAccess();

        public Runner(IntPtr ptr) : base(ptr) { }

        private void Update()
        {
            if (!UnityEngine.Input.anyKeyDown)
                return;

            try
            {
                if (Pressed(Plugin.NextTab))
                {
                    Switch(screen => Tabs.Cycle(screen, 1));
                    return;
                }

                if (Pressed(Plugin.PreviousTab))
                {
                    Switch(screen => Tabs.Cycle(screen, -1));
                    return;
                }

                if (Pressed(Plugin.NextSubTab))
                {
                    Switch(screen => Tabs.CycleSub(screen, 1));
                    return;
                }

                if (Pressed(Plugin.PreviousSubTab))
                {
                    Switch(screen => Tabs.CycleSub(screen, -1));
                    return;
                }

                foreach (KeyValuePair<EInventoryTab, ConfigEntry<KeyCode>> jump in Plugin.JumpKeys)
                {
                    if (!Pressed(jump.Value))
                        continue;

                    EInventoryTab tab = jump.Key;
                    Switch(screen => Tabs.Jump(screen, tab));
                    return;
                }
            }
            catch (Exception e)
            {
                Plugin.LogError(e);
            }
        }

        private static void Switch(Action<InventoryScreen> action)
        {
            if (!Plugin.EnableInMainMenu.Value && SceneManager.GetSceneByName(MenuSceneName).isLoaded)
                return;

            // function to prevent the mod from overriding the stash search function and item rotation
            if (IsTyping() || UnityEngine.Input.GetMouseButton(0))
                return;

            var ui = CommonUI.Instance;
            if (ui == null)
                return;

            var screen = ui.InventoryScreen;
            if (screen == null || !screen.isActiveAndEnabled)
                return;

            action(screen);
        }

        private static bool Pressed(ConfigEntry<KeyCode> key)
        {
            return key.Value != KeyCode.None && UnityEngine.Input.GetKeyDown(key.Value);
        }

        private static bool IsTyping()
        {
            GameObject selected = EventSystem.current?.currentSelectedGameObject;
            return selected != null && selected.GetComponent<TMPro.TMP_InputField>() != null;
        }
    }
}
