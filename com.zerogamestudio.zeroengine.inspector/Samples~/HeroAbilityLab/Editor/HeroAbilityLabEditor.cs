using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI.Toolkit;
using ZeroEngine.Inspector;

namespace ZeroEngine.Inspector.Samples.HeroAbilityLab.Editor
{
    /// <summary>
    /// Demonstrates combining ZeroEngine Inspector safe draft review with Editor UI 2.0's
    /// fuzzy-searchable ZeTypePickerPopup on pure Unity [SerializeReference] ScriptableObjects (zero Odin required).
    /// </summary>
    public static class HeroAbilityLabEditor
    {
        private const string OpenWorkbenchMenu = "Tools/ZeroEngine/Inspector/Hero Ability Lab/Open Selected Ability Workbench";
        private const string AddStepMenu = "Tools/ZeroEngine/Inspector/Hero Ability Lab/Add Polymorphic Step (Type Picker)";
        private const string DraftDamageMenu = "Tools/ZeroEngine/Inspector/Hero Ability Lab/Draft Safe Damage Proposal";

        private static IDisposable activeRegistration;

        public static IReadOnlyList<ZePickerOption> BuildStepOptions()
        {
            return new List<ZePickerOption>
            {
                new ZePickerOption(
                    "damage",
                    "Hit Burst (伤害段)",
                    "HeroDamageStep · Base damage multiplier and stagger impulse",
                    "Combat",
                    "damage hit burst multiplier stagger 伤害 爆发 削韧",
                    ZeTone.Danger,
                    typeof(HeroDamageStep)),
                new ZePickerOption(
                    "dash",
                    "Forward Dash (突进位移)",
                    "HeroDashStep · Directional movement with optional i-frames",
                    "Mobility",
                    "dash move mobility blink iframe 位移 突进 冲刺 无敌帧",
                    ZeTone.Info,
                    typeof(HeroDashStep)),
                new ZePickerOption(
                    "shield",
                    "Barrier Shield (护盾吸收)",
                    "HeroShieldStep · Temporary damage absorption barrier",
                    "Defense",
                    "shield barrier guard defense 护盾 防御 吸收",
                    ZeTone.Success,
                    typeof(HeroShieldStep)),
                new ZePickerOption(
                    "status",
                    "Apply Status (施加状态)",
                    "HeroStatusStep · Stackable elemental debuff or buff",
                    "Status",
                    "status burn freeze shock debuff buff 状态 灼烧 冰冻 异常",
                    ZeTone.Warning,
                    typeof(HeroStatusStep))
            };
        }

        [MenuItem(OpenWorkbenchMenu, true)]
        private static bool CanOpenSelected() => Selection.activeObject is HeroAbilityProfile;

        [MenuItem(OpenWorkbenchMenu)]
        private static void OpenSelected()
        {
            if (Selection.activeObject is HeroAbilityProfile profile)
                InspectorWorkbench.Open(profile, arrange: false);
        }

        [MenuItem(AddStepMenu, true)]
        private static bool CanAddStep() => Selection.activeObject is HeroAbilityProfile;

        [MenuItem(AddStepMenu)]
        private static void OpenStepPicker()
        {
            if (!(Selection.activeObject is HeroAbilityProfile profile))
                return;

            Rect anchor = new Rect(Screen.currentResolution.width * 0.4f, Screen.currentResolution.height * 0.3f, 360f, 24f);
            ZeTypePickerPopup.OpenDropdown(
                anchor,
                BuildStepOptions(),
                selected =>
                {
                    if (selected == null || !(selected.Payload is Type stepType))
                        return;
                    if (!(Activator.CreateInstance(stepType) is HeroAbilityStep step))
                        return;
                    Undo.RecordObject(profile, "Add Hero Ability Step");
                    if (profile.steps == null)
                        profile.steps = new List<HeroAbilityStep>();
                    profile.steps.Add(step);
                    EditorUtility.SetDirty(profile);
                },
                placeholder: "Search step type / 中文别名…",
                width: 380f,
                height: 300f);
        }

        [MenuItem(DraftDamageMenu, true)]
        private static bool CanDraftDamage() =>
            Selection.activeObject is HeroAbilityProfile &&
            InspectorWorkbench.Enabled &&
            !InspectorReview.HasPendingProposal;

        [MenuItem(DraftDamageMenu)]
        private static void DraftDamageProposal()
        {
            if (!(Selection.activeObject is HeroAbilityProfile profile))
                return;

            activeRegistration?.Dispose();
            activeRegistration = InspectorReview.Register(
                profile,
                "hero-ability-lab",
                profile.name,
                "baseDamage",
                InspectorFieldOrigin.Authored,
                "Hero Ability Lab · Sample Draft");

            try
            {
                var targets = InspectorReview.Resolve("hero-ability-lab");
                if (targets.Length != 1)
                    return;

                var item = targets[0];
                string proposed = item.current == "150" ? "120" : "150";
                InspectorReview.Draft(item.fingerprint, item.current, proposed);
                InspectorWorkbench.OpenReview();
            }
            catch (Exception error)
            {
                Debug.LogWarning(error.Message, profile);
            }
        }
    }
}
