global using ModSupport;
using System;
using System.IO;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ModSupport
{
    internal static class NativeSettings
    {
        private static string Prefix;
        internal static string SaveFolder => service.SaveFolder;
        internal static IDebugConsole Log { get; private set; }
        private static ISettingsService service;

        internal static ContentPackage Init(string packageName)
        {
            Prefix = System.Xml.XmlConvert.EncodeLocalName(packageName);
            Log = PluginServiceProvider.GetService<IDebugConsole>();
            service = PluginServiceProvider.GetService<ISettingsService>();
            return service.ContentPackage;
        }

        private static LocalizedString Label(string key) => TextManager.Get(Prefix + "." + key + ".DisplayName");

        private static T Add<T>(T setting) where T : ISetting
        {
            setting.ShowInUI = true;
            service.RegisterSetting(setting);
            return setting;
        }

        internal static BooleanSetting Toggle(string key, string tip = null) =>
            Add(new BooleanSetting(key.ToIdentifier(), true, Label(key))
            {
                SyncMode = SettingSyncMode.NoSync,
                ToolTip = tip == null ? null : TextManager.Get(Prefix + "." + key + "." + tip)
            });

        // Import once, before the game loads the registered settings from ModData.
        internal static void ImportLegacy()
        {
            try
            {
                string legacy = Path.Combine("Data", "Mods", Prefix, "SettingsData.xml");
                if (!File.Exists(legacy) || File.Exists(Path.Combine(SaveFolder, Barotrauma.IO.File.SanitizeName(service.ContentPackage.Name) + "Settings.xml"))) return;
                var data = XElement.Load(legacy).Element(Prefix);
                if (data == null) return;
                foreach (var setting in service.RegisteredSettings)
                {
                    string value = (string)data.Element(setting.Identifier.Value)?.Attribute("Value");
                    if (value == null) continue;
                    if (setting is BooleanSetting flag && bool.TryParse(value, out bool enabled)) flag.Value = enabled;
                    if (setting is IntSetting number && int.TryParse(value, out int n))
                        number.Value = Math.Clamp(n, number.Range.X, number.Range.Y);
                    if (setting is StringSetting choice) choice.Load(new XElement("Setting", new XAttribute("value", value)));
                }
                service.Save();
            }
            catch (Exception ex) { Log.AddWarning("Could not import previous settings: " + ex.Message); }
        }
        internal static IntSetting Number(string key, int initial, int min, int max, int step) =>
            Add(new IntSetting(key.ToIdentifier(), initial, Label(key))
            {
                SyncMode = SettingSyncMode.NoSync, Range = new Point(min, max), StepValue = step,
                ToolTip = TextManager.Get(Prefix + "." + key + ".Tooltip")
            });

        internal static StringSetting Choice(string key, string initial, params string[] choices) =>
            Add(new DropdownSetting(key, initial, choices));

        private sealed class DropdownSetting : StringSetting
        {
            private readonly string[] choices;

            public DropdownSetting(string key, string initial, string[] choices)
                : base(key.ToIdentifier(), initial, NativeSettings.Label(key))
            {
                this.choices = choices;
                SyncMode = SettingSyncMode.NoSync;
            }

            public override void Load(XElement element)
            {
                base.Load(element);
                if (Array.IndexOf(choices, Value) < 0) Value = DefaultValue;
            }

            public override void CreateUI()
            {
                MainUI = new GUIFrame(new RectTransform(new Vector2(1f, 0.13f), null), style: null);
                var group = new GUILayoutGroup(new RectTransform(Vector2.One, MainUI.RectTransform));
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.4f), group.RectTransform), Label);
                var list = new GUIDropDown(new RectTransform(new Vector2(1f, 0.6f), group.RectTransform), elementCount: choices.Length);
                foreach (var choice in choices)
                    list.AddItem(NativeSettings.Label(Identifier.Value + "." + choice), choice);
                list.SelectItem(PendingValue);
                list.OnSelected = (_, item) =>
                {
                    if (item is string selected) PendingValue = selected;
                    return true;
                };
                list.OnAddedToGUIUpdateList = _ =>
                {
                    list.Enabled = CanClientEdit;
                    if (!Equals(list.SelectedData, PendingValue)) list.SelectItem(PendingValue);
                };
            }
        }
    }
}
