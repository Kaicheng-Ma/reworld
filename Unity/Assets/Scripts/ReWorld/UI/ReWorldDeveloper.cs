#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Contracts;
using ReWorld.Game;
using UnityEngine;
using UnityEngine.UI;

namespace ReWorld.UI
{
    public sealed partial class ReWorldShell
    {
        private Essence debugEssence;
        private DuplicateStatus debugDuplicate;
        private long displayedDebugMapRevision = -1;
        private ExploreMapView displayedDebugMap;

        private void BuildDeveloperSettings(RectTransform panel)
        {
            if (debug == null)
            {
                UiKit.Button(panel, "Enter DEBUG", () => Confirm("Open DEBUG save?",
                    "Open the isolated developer save for simulated walks and building.", () => ToggleDebug()));
                return;
            }

            UiKit.Button(panel, "Return to NORMAL", () => ToggleDebug(), true);
            UiKit.Button(panel, "Edit resources", OpenDebugResources);
            UiKit.Button(panel, "Edit game date", OpenDebugDate);
            UiKit.Button(panel, "Unlock blueprints", () => OpenDebugBlueprints(0));
            UiKit.Button(panel, "Open simulated walk", () => Navigate(Page.Explore));
            UiKit.Button(panel, "Reset DEBUG save", () => Confirm("Reset DEBUG?",
                "This resets the developer save.", () => DebugResult(debug.ResetDebug())));
        }

        private void OpenDebugResources()
        {
            var sheet = OpenSheet("DEBUG resource editor");
            UiKit.Label(sheet, "DEBUG resources", 21, UiKit.Ink, true);
            var balance = debug.Snapshot()["balance"];
            var keys = (Essence[])Enum.GetValues(typeof(Essence));

            var balances = UiKit.Row(sheet, "Vitality and land");
            var vitality = DebugField(balances, "Vitality", (long)balance["vitality"], 19);
            var land = DebugField(balances, "Land", (long)balance["land"], 19);
            var fields = new InputField[keys.Length];
            for (int i = 0; i < fields.Length; i += 2)
            {
                var row = UiKit.Row(sheet, "Essence balances");
                for (int column = i; column < i + 2; column++)
                {
                    Essence essence = keys[column];
                    fields[column] = DebugField(row, Title(essence.ToString()),
                        balance["essence"].Value<long>(essence.ToString()), 19);
                }
            }

            var message = UiKit.Label(sheet, "", 13, UiKit.Warning);
            UiKit.Button(sheet, "Fill demo values", () =>
            {
                vitality.text = "300";
                land.text = "32";
                foreach (var field in fields) field.text = "30";
            }, false, 37);
            DebugSheetButtons(sheet, () =>
            {
                bool valid = ReadAmount(vitality, out long v) & ReadAmount(land, out long l);
                var materials = new Dictionary<Essence, long>();
                for (int i = 0; i < keys.Length; i++)
                {
                    valid &= ReadAmount(fields[i], out long amount);
                    materials.Add(keys[i], amount);
                }
                if (!valid)
                {
                    Set(message, "Enter a non-negative whole number in each field.");
                    return;
                }
                CompleteDebugSheet(debug.SetDebugBalances(v, l, materials), message);
            });
        }

        private static bool ReadAmount(InputField field, out long amount) =>
            long.TryParse(field.text, NumberStyles.None, CultureInfo.InvariantCulture, out amount);

        private void OpenDebugDate()
        {
            var sheet = OpenSheet("DEBUG game date");
            UiKit.Label(sheet, "DEBUG game date", 21, UiKit.Ink, true);
            var field = DebugField(sheet, "Date (YYYY-MM-DD)", debug.GameDate, 10);
            var message = UiKit.Label(sheet, "", 13, UiKit.Warning);
            var choices = UiKit.Row(sheet, "Date shortcuts");
            UiKit.Button(choices, "December 25", () => field.text = debug.GameDate.Substring(0, 4) + "-12-25");
            UiKit.Button(choices, "Use device date", () => CompleteDebugSheet(debug.SetDebugDate(null), message));
            DebugSheetButtons(sheet, () =>
            {
                if (!DateTime.TryParseExact(field.text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _))
                {
                    Set(message, "Enter a valid date in YYYY-MM-DD format.");
                    return;
                }
                CompleteDebugSheet(debug.SetDebugDate(field.text), message);
            });
        }

        private void OpenDebugBlueprints(int selected)
        {
            var assets = art?.assets;
            if (assets == null || assets.Length == 0)
            {
                Say("Blueprints are still loading.");
                return;
            }

            var sheet = OpenSheet("DEBUG blueprint selection");
            UiKit.Label(sheet, "DEBUG blueprint unlock", 21, UiKit.Ink, true);
            var asset = assets[selected];
            var selection = UiKit.Row(sheet, "Blueprint selection");
            UiKit.Button(selection, "‹", () => OpenDebugBlueprints((selected + assets.Length - 1) % assets.Length),
                false, 41, 44);
            var name = UiKit.Label(selection, DisplayAsset(asset.assetId), 16, UiKit.Ink, true, TextAnchor.MiddleCenter);
            UiKit.Element(name.rectTransform, -1, -1, -1, 3);
            UiKit.Button(selection, "›", () => OpenDebugBlueprints((selected + 1) % assets.Length), false, 41, 44);
            bool unlocked = debug.DescribeBlueprint(asset.assetId)?.Value<bool>("unlocked") == true;
            UiKit.Label(sheet, $"{selected + 1} / {assets.Length} · {(unlocked ? "Unlocked" : "Locked")}",
                13, UiKit.Muted, false, TextAnchor.MiddleCenter);
            var message = UiKit.Label(sheet, "", 13, UiKit.Warning);
            UiKit.Button(sheet, "Unlock all blueprints", () => CompleteDebugSheet(debug.UnlockDebugBlueprint(), message));
            DebugSheetButtons(sheet, () => CompleteDebugSheet(debug.UnlockDebugBlueprint(asset.assetId), message),
                "Unlock selected");
        }

        private static InputField DebugField(Transform parent, string name, long value, int limit) =>
            DebugField(parent, name, value.ToString(CultureInfo.InvariantCulture), limit, true);

        private static InputField DebugField(Transform parent, string name, string value, int limit, bool number = false)
        {
            var group = UiKit.Stack(parent, name, 3);
            UiKit.Element(group, -1, 0, 0, 1);
            UiKit.Label(group, name, 12, UiKit.Muted);
            var box = UiKit.Rect(group, name + " input");
            UiKit.Element(box, 41);
            var field = box.gameObject.AddComponent<InputField>();
            field.targetGraphic = UiKit.Surface(box, UiKit.Soft, true, true);
            var valueLabel = UiKit.Label(box, "", 15, UiKit.Ink);
            UiKit.Anchor(valueLabel.rectTransform, Vector2.zero, Vector2.one,
                new Vector2(10, 2), new Vector2(-10, -2));
            valueLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
            valueLabel.verticalOverflow = VerticalWrapMode.Truncate;
            field.textComponent = valueLabel;
            field.contentType = number ? InputField.ContentType.IntegerNumber : InputField.ContentType.Standard;
            field.characterLimit = limit;
            field.text = value;
            return field;
        }

        private void DebugSheetButtons(Transform parent, Action apply, string label = "Apply")
        {
            var row = UiKit.Row(parent, "Apply or cancel");
            UiKit.Button(row, "Cancel", CloseConfirmation);
            UiKit.Button(row, label, apply, true);
        }

        private void CompleteDebugSheet(CommandResult result, Text status)
        {
            if (result.Code == "PENDING")
            {
                CloseConfirmation();
                DebugResult(result);
            }
            else Set(status, Friendly(result.Code));
        }

        // Project the committed DEBUG session into the existing Explore presentation without a JNI provider.
        private void RefreshDebugWalkData()
        {
            var walk = snapshot?["debugWalk"];
            string state = walk?.Value<string>("state") ?? "IDLE";
            session = new JObject
            {
                ["state"] = state, ["activeSeconds"] = walk?.Value<long>("activeSeconds") ?? 0,
                ["sessionId"] = walk?.Value<string>("id"), ["newRegionsThisSession"] = walk?.Value<int>("newRegions") ?? 0,
                ["simulatedDiscovery"] = walk?.Value<string>("lastDiscovery")
            };
            if (map == null || (displayedDebugMap == map && displayedDebugMapRevision == revision)) return;

            var regions = snapshot?["lifetime"]?["regions"]?.Values<string>() ?? Enumerable.Empty<string>();
            var records = new JArray(regions.Select(region => new JObject { ["regionId"] = region }));
            string current = state == "ACTIVE" ? walk?.Value<string>("currentRegionId") : null;
            displayedDebugMap = map;
            displayedDebugMapRevision = revision;
            mapPage = new JObject { ["totalVisited"] = records.Count, ["records"] = records, ["currentRegionId"] = current };
            map.Display(mapPage, current != null);
        }

        private void BuildDebugWalkActions(Transform panel, string state)
        {
            void ChangeState(SessionStatus next) => DebugResult(debug.SetDebugWalkState(next));
            if (state is "IDLE" or "ENDED")
            {
                UiKit.Button(panel, "Start simulated walk", () => ChangeState(SessionStatus.ACTIVE), true);
                return;
            }

            var controls = UiKit.Row(panel, "Simulated walk lifecycle");
            bool active = state == "ACTIVE";
            UiKit.Button(controls, active ? "Pause" : "Resume",
                () => ChangeState(active ? SessionStatus.PAUSED : SessionStatus.ACTIVE), true);
            UiKit.Button(controls, "End walk", () => ChangeState(SessionStatus.ENDED));
            if (!active) return;

            var timeOrCell = UiKit.Row(panel, "Simulated time and cell");
            UiKit.Button(timeOrCell, "Add 5 minutes", () => DebugResult(debug.AddDebugWalkTime(300)));
            UiKit.Button(timeOrCell, "Add a test cell", () => DebugResult(debug.VisitDebugCell()));
            var kinds = UiKit.Row(panel, "Simulated discovery options");
            UiKit.Button(kinds, Title(debugEssence.ToString()), () =>
            {
                debugEssence = (Essence)(((int)debugEssence + 1) % 6);
                exploreSignature = null;
                RefreshExplore();
            });
            UiKit.Button(kinds, Title(debugDuplicate.ToString()), () =>
            {
                debugDuplicate = (DuplicateStatus)(((int)debugDuplicate + 1) % 3);
                exploreSignature = null;
                RefreshExplore();
            });
            var results = UiKit.Row(panel, "Simulated analysis results");
            UiKit.Button(results, "Simulate discovery", () => DebugResult(debug.SimulateDebugDiscovery(debugEssence, debugDuplicate)), true);
            UiKit.Button(results, "Simulate no match", () => DebugResult(debug.SimulateDebugDiscoveryFailure()));
            string last = session?.Value<string>("simulatedDiscovery");
            if (!string.IsNullOrEmpty(last)) UiKit.Label(panel, last, 13, UiKit.Muted);
        }
    }
}
#endif
