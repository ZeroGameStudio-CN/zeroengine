using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Inspector.Samples.HeroAbilityLab
{
    public enum HeroElement
    {
        Physical,
        Flame,
        Frost,
        Volt,
        Void
    }

    public enum HeroCastStyle
    {
        Instant,
        Channeled,
        Charged
    }

    [Serializable]
    public abstract class HeroAbilityStep
    {
        public string label = "Step";
        public float delaySeconds = 0f;
    }

    [Serializable]
    public sealed class HeroDamageStep : HeroAbilityStep
    {
        public float multiplier = 1.25f;
        public float staggerForce = 3.5f;
        public bool triggersOnHit = true;

        public HeroDamageStep()
        {
            label = "Hit Burst";
        }
    }

    [Serializable]
    public sealed class HeroDashStep : HeroAbilityStep
    {
        public float distanceMeters = 4.5f;
        public float durationSeconds = 0.22f;
        public bool grantInvulnerability = true;

        public HeroDashStep()
        {
            label = "Forward Dash";
        }
    }

    [Serializable]
    public sealed class HeroShieldStep : HeroAbilityStep
    {
        public float shieldAmount = 60f;
        public float durationSeconds = 4f;

        public HeroShieldStep()
        {
            label = "Frost Barrier";
        }
    }

    [Serializable]
    public sealed class HeroStatusStep : HeroAbilityStep
    {
        public string statusId = "burn";
        public int stacks = 2;
        public float durationSeconds = 5f;

        public HeroStatusStep()
        {
            label = "Apply Status";
        }
    }

    [CreateAssetMenu(menuName = "ZeroEngine/Inspector Samples/Hero Ability Profile")]
    public sealed class HeroAbilityProfile : ScriptableObject
    {
        [Tooltip("Stable config identifier used by runtime lookup tables.")]
        public string abilityId = "ability.hero.sample";

        [Tooltip("Player-facing title shown in HUD and tooltips.")]
        public string displayName = "Sample Ability";

        [TextArea(2, 4)]
        [Tooltip("Designer summary describing combo role and feel.")]
        public string description = "Pure Unity ScriptableObject sample showcasing ZeroEngine Inspector widgets, safe draft diff, and native [SerializeReference] steps.";

        public HeroElement element = HeroElement.Flame;
        public HeroCastStyle castStyle = HeroCastStyle.Instant;

        [Tooltip("Base damage before weapon scaling.")]
        public float baseDamage = 120f;

        [Tooltip("Critical hit probability from 0 to 1.")]
        public float critChance = 0.25f;

        [Tooltip("Minimum and maximum effective reach in metres.")]
        public Vector2 effectiveRange = new Vector2(1.5f, 6.5f);

        [Tooltip("Horizontal and vertical impulse applied on hit.")]
        public Vector2 knockbackVector = new Vector2(2.4f, 0.8f);

        [Tooltip("Cooldown duration in seconds.")]
        public float cooldownSeconds = 6f;

        [Tooltip("Energy/mana required to trigger.")]
        public int manaCost = 24;

        [Tooltip("Maximum stored charges.")]
        public int charges = 1;

        public bool canCrit = true;
        public bool interruptible = false;

        [Tooltip("Damage scaling across distance from 0 (close) to 1 (max range).")]
        public AnimationCurve damageFalloff = AnimationCurve.EaseInOut(0f, 1f, 1f, 0.65f);

        public Color accentColor = new Color(0.95f, 0.36f, 0.24f, 1f);
        public AudioClip impactAudio;

        [SerializeReference]
        public List<HeroAbilityStep> steps = new List<HeroAbilityStep>();
    }
}
