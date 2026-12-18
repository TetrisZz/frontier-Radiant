using Robust.Shared.Audio;
using Content.Shared.Humanoid;
using Content.Shared.Tag;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom.Prototype.Array;

namespace Content.Shared.Chat.Prototypes
{
    [Prototype("interaction")]
    [Serializable] //Never add NetSerialization here.
    public sealed partial class InteractionPrototype : IPrototype, IInheritingPrototype
    {
        [IdDataField]
        public string ID { get; set; } = default!;

        /// <inheritdoc />
        [ParentDataField(typeof(AbstractPrototypeIdArraySerializer<InteractionPrototype>))]
        public string[]? Parents { get; private set; }

        /// <inheritdoc />
        [NeverPushInheritance]
        [AbstractDataField]
        public bool Abstract { get; private set; }

        [DataField(required: true)]
        public string Name = default!;

        [DataField]
        public string Icon = "/Textures/_radiant/Interface/InteractionPanel/heart.png";

        [DataField("delay")]
        public float DoAfterDelay { get; set; } = 0f;

        [DataField("erp")]
        public bool ERP { get; set; } = false;

        /// <summary>
        /// Radiant sector: this interaction places the initiator's climax fluid on/in the partner.
        /// Legacy penetration interactions are also recognized by their IDs on the server.
        /// </summary>
        [DataField("penetrative")]
        public bool Penetrative { get; set; }

        [DataField("solo")]
        public bool Solo { get; set; } = false;

        [DataField("category")]
        public string Category { get; set; } = "body";

        [DataField("interactSound")]
        public SoundSpecifier? InteractSound;

        [DataField("points")]
        public int Points { get; set; } = 0;

        /// <summary>
        /// Optional YAML alias for <see cref="Points"/> (same meaning as emote <c>arousalPoints</c>).
        /// If non-zero, overrides <see cref="Points"/> for arousal gain from the interaction panel.
        /// </summary>
        [DataField("arousalPoints")]
        public int ArousalPoints { get; set; }

        /// <summary>
        /// Arousal added on successful panel interaction (server).
        /// Ordinary interactions give half their configured gain, rounded down.
        /// </summary>
        public int EffectiveArousal
        {
            get
            {
                var baseVal = ArousalPoints != 0 ? ArousalPoints : Points;
                if (baseVal <= 0)
                    return 0;

                return ERP ? baseVal : baseVal / 2;
            }
        }

        /// <summary>
        /// When positive, the interaction target receives this fraction of the initiator's arousal gain (same base as <see cref="EffectiveArousal"/>).
        /// </summary>
        [DataField]
        public float PartnerArousalMultiplier { get; set; }

        [DataField("soundPerceivedByOthers")]
        public bool SoundPerceivedByOthers = true;

        [DataField("useDelay")]
        public TimeSpan UseDelay { get; set; } = TimeSpan.FromSeconds(2);

        [DataField("userMessages")]
        public List<string> UserMessages = new();

        [DataField("targetMessages")]
        public List<string> TargetMessages = new();

        [DataField("otherMessages")]
        public List<string> OtherMessages = new();

        [DataField]
        public List<string>? AllowedGenders = new() { "all" };

        [DataField]
        public List<string>? AllowedSpecies = new() { "all" };

        [DataField]
        public List<string>? BlackListSpecies;

        [DataField]
        public List<string>? NearestAllowedGenders = new() { "all" };

        [DataField]
        public List<string>? NearestAllowedSpecies = new() { "all" };

        [DataField]
        public List<string>? OneRequiredClothingSlots;

        [DataField]
        public List<string>? RequiredClothingSlots;

        /// <summary>
        /// Occupied slots blocking the initiator. Overrides legacy RequiredClothingSlots;
        /// an explicit empty list means no restriction for this participant.
        /// </summary>
        [DataField]
        public List<string>? UserBlockedClothingSlots;

        /// <summary>Partner slots; overrides legacy RequiredClothingSlots and OneRequiredClothingSlots.</summary>
        [DataField]
        public List<string>? TargetBlockedClothingSlots;

        /// <summary>Untie an active accessory with this tag in the target's neck slot.</summary>
        [DataField]
        public ProtoId<TagPrototype>? TargetNeckwearToUntie;

        [DataField]
        public List<HumanoidBodyFeature>? UserRequiredBodyFeatures;

        [DataField]
        public List<HumanoidBodyFeature>? TargetRequiredBodyFeatures;

        [DataField]
        public bool RequiresStrapon { get; set; } = false;

        [DataField]
        public bool RequiresVibrator { get; set; } = false;

        [DataField]
        public bool RequiresDildo { get; set; } = false;

        [DataField]
        public List<string>? TargetEntityId;
    }
}
