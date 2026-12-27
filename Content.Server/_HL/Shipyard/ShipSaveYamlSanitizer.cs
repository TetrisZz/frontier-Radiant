using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Content.Server._HL.Shipyard;

/// <summary>
/// Centralized ship-save YAML sanitization logic used by shipyard save/export flows.
/// Keep player-facing exceptions in Resources/ServerInfo/_radiant/Guidebook/ShipSaving.xml up to date.
/// </summary>
public static class ShipSaveYamlSanitizer
{
    // Implants that should not persist when found inside implanters during ship save.
    private static readonly HashSet<string> BlockedContainedImplantPrototypes = new(StringComparer.Ordinal)
    {
        "DeathRattleImplantColcomm",
        "RadioImplantColcomm",
        "UplinkImplant",
    };

    // Components stripped from all entities during ship-save export.
    // Add new always-remove component types here.
    private static readonly HashSet<string> FilteredTypes = new(StringComparer.Ordinal)
    {
        "Joint",
        "StationMember",
        "NavMap",
        "ShuttleDeed",
        "LinkedLifecycleGridParent",
        "ShipOwnership",
        "DeviceNetwork",
        "DeviceNetworkComponent",
        "Docking",
        "ActionGrant",
        "Mind",
        "MindContainer",
        "VendingMachine",
        "Forensics",
        "PinpointerTarget",
    };

    // Fill components that are normally removed from ship saves.
    private static readonly HashSet<string> FillComponentTypes = new(StringComparer.Ordinal)
    {
        "StorageFill",
        "ContainerFill",
        "EntityTableContainerFill",
        "SurplusBundle",
    };

    // Prototype-level exceptions that are allowed to keep fill components.
    // Add prototype IDs here when forced fill removal breaks a specific entity type.
    private static readonly HashSet<string> FillComponentWhitelistPrototypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "AirAlarm",
    };

    // Prototype IDs that should never be included in ship exports.
    // Add non-ship entities here to drop them entirely.
    private static readonly HashSet<string> FilteredPrototypes = new(StringComparer.OrdinalIgnoreCase)
    {
        // Machines & circuitboards
        // While moving this into a SavingContraband component remove it one by one
        "CommsComputerCircuitboard",
        "ComputerDNAScanner",
        "ComputerExpeditionDiskPrinter",
        "ComputerFundingAllocation",
        "ComputerPsionicsRecords",
        "ComputerRoboticsControl",
        "ComputerShuttleRecords",
        "ComputerTabletopShuttleAntag",
        "DnaScannerConsoleComputerCircuitboard",
        "IDComputerCircuitboard",
        "StationAiUploadComputer",
        // Vending machines
        "DEBUGVendingMachineAmmoBoxes",
        "DEBUGVendingMachineMagazines",
        "DEBUGVendingMachineRangedWeapons",
        "VendingMachineAmmoPOI",
        "VendingMachineAstroVendPOI",
        "VendingMachineBoozePOI",
        "VendingMachineBountyVendPOI",
        "VendingMachineCigsPOI",
        "VendingMachineEngivendPOI",
        "VendingMachineExpeditionaryFlatpackVend",
        "VendingMachineFlatpackVend",
        "VendingMachineFuelVend",
        "VendingMachineGamesPOI",
        "LessLethalVendingMachinePOI",
        "VendingMachineMediDrobePOI",
        "VendingMachineMercVend",
        "VendingMachinePickNPackPOI",
        "VendingMachinePottedPlantVendPOI",
        "VendingMachineSalvagePOI",
        "VendingMachineSyndieContraband",
        "VendingMachineTankDispenserEVAPOI",
        "VendingMachineVendomatPOI",
        "VendingMachineYouToolPOI",
        // Everything else
        "PortalBlue",
        "PortalRed",
        "ReactorGasPipe",
    };

    // Entity-level exclusion by component signature.
    // If an entity has any of these components it is removed from export,
    // unless allowed by ComponentExclusionExceptions below.
    private static readonly HashSet<string> FilteredEntityByComponentTypes = new(StringComparer.Ordinal)
    {
        "CommunicationsConsole",
        "ContrabandPalletConsole",
        "CriminalRecordsConsole",
        "DnaSequenceInjector",
        "DoorRemote",
        "EmergencyShuttleConsole",
        // "GeneralStationRecordConsole",
        "GeneticAnalyzer",
        "Ghost",
        "GhostRole",
        "HumanoidAppearance",
        "IdCard",
        "IdCardConsole",
        "MarketConsole",
        "NFCargoOrderConsole",
        "Pda",
        "ShipyardConsole",
        "Store",
    };

    // Component exclusion exceptions: keep entity when both component and its paired exception component exist.
    private static readonly Dictionary<string, string> ComponentExclusionExceptions = new(StringComparer.Ordinal)
    {
        ["ShipyardConsole"] = "ShipyardListing",
        ["DoorRemote"] = "GridAccess",
    };

    // Triad: serialized entity references outside ContainerContainer and Storage, which are the only
    // two the prune below originally knew about. Anything dropped during sanitation, such as a mob
    // filtered out by HumanoidAppearance while still buckled to a chair, left its uid behind in these
    // fields and the loader then reported an invalid EntityUid reference for that component.
    //
    // Unordered sets and lists: the entry is removed outright.
    private static readonly Dictionary<string, string> UidSetFields = new(StringComparer.Ordinal)
    {
        ["EmbeddedContainer"] = "embeddedObjects",
        ["Strap"] = "buckledEntities",
        ["OreSilo"] = "clients",
        ["ShipGuestAccess"] = "guestIdCards",
        ["FactionException"] = "ignored",
        ["TargetSeekerAlertGrid"] = "alerters",
    };

    // Components carrying a second uid collection, since the table above is keyed by component name.
    private static readonly Dictionary<string, string> UidSetFieldsSecondary = new(StringComparer.Ordinal)
    {
        ["ShipGuestAccess"] = "guestCyborgs",
        ["FactionException"] = "hostiles",
    };

    // Positional sequences: the entry is nulled in place, never removed. A revolver's ammo slots are
    // indexed by cylinder position and the component asserts the count matches its capacity on init,
    // so shortening the sequence would rotate every remaining round onto the wrong chamber.
    private static readonly Dictionary<string, string> UidSlotFields = new(StringComparer.Ordinal)
    {
        ["RevolverAmmoProvider"] = "ammoSlots",
    };

    // Single optional references: the field is nulled. Only nullable fields belong here.
    // Action entities live in the acting mob's container, and the mob is not what gets saved, so these
    // are dangling by construction on any ship that had someone holding the item when it was saved.
    private static readonly Dictionary<string, string[]> UidScalarFields = new(StringComparer.Ordinal)
    {
        ["EmbeddableProjectile"] = ["embeddedIntoUid"],
        ["CombatMode"] = ["combatToggleActionEntity"],
        ["HealOnBuckle"] = ["sleepAction"],
        ["HandheldLight"] = ["toggleActionEntity", "selfToggleActionEntity"],
        ["ToggleableClothing"] = ["actionEntity", "clothingUid"],
        ["BorgModule"] = ["installedEntity"],
        ["SelectableBorgModule"] = ["moduleSwapActionEntity"],
        ["Action"] = ["attachedEntity", "container", "entIcon"],
        ["ShuttleConsoleJobSlots"] = ["owningStation"],
        ["StoreRefund"] = ["storeEntity"],
        ["Jukebox"] = ["audioStream"],
        ["Organ"] = ["body", "originalBody"],
        // Clear links to silos outside the saved ship. Onboard silos and their clients
        // can keep their links, while both load without material reserves.
        ["OreSiloClient"] = ["silo"],
        ["GridAccess"] = ["linkedShuttleUid"],
    };

    // Non-nullable references, where nulling the field would just trade one load error for another.
    // The reference is the component's whole reason to exist, so if it points at nothing the component
    // is meaningless and goes with it. VendingMachinePurchase records which grid bought from a machine;
    // a purchase belonging to a grid that is not in the save cannot be acted on.
    private static readonly Dictionary<string, string> UidRequiredFieldsDropComponent = new(StringComparer.Ordinal)
    {
        ["VendingMachinePurchase"] = "purchaseGrid",
    };

    // Entity prototypes removed by the 2026-08 xenoarchaeology rework whose entities are dropped from
    // a ship file on load. Only the legacy grant action lives here: the artifact bodies themselves are
    // renamed to their node-graph replacements by triad_migration.yml instead, which this scrub must
    // not duplicate. Dropping the group here (rather than leaving it to the migration's null entry)
    // lets the reference prune below clean up the container slots that pointed at it.
    private static readonly HashSet<string> LegacyRemovedEntityPrototypes = new(StringComparer.Ordinal)
    {
        "ActionArtifactActivate",
    };

    // Component types the 2026-08 xenoarchaeology rework deleted from the codebase. A ship saved on
    // the legacy build can carry these nodes on its (now renamed) artifacts; the deserializer skips an
    // unregistered component anyway, this just does it without an error line per node. Four legacy
    // names were re-registered by the rework with new data shapes (AnalysisConsole, ArtifactAnalyzer,
    // NodeScanner, SuppressArtifactContainer) and are deliberately absent: those are live components
    // on current saves and their nodes must reach the loader.
    private static readonly HashSet<string> LegacyRemovedComponentTypes = new(StringComparer.Ordinal)
    {
        "ActiveArtifactAnalyzer",
        "ActiveScannedArtifact",
        "Artifact",
        "ArtifactAnchorTrigger",
        "ArtifactDamageTrigger",
        "ArtifactDeathTrigger",
        "ArtifactElectricityTrigger",
        "ArtifactExamineTrigger",
        "ArtifactGasTrigger",
        "ArtifactHeatTrigger",
        "ArtifactInteractionTrigger",
        "ArtifactLandTrigger",
        "ArtifactMagnetTrigger",
        "ArtifactMicrowaveTrigger",
        "ArtifactMusicTrigger",
        "ArtifactPressureTrigger",
        "ArtifactTimerTrigger",
        "BiasedArtifact",
        "ChargeBatteryArtifact",
        "ChemicalPuddleArtifact",
        "DamageNearbyArtifact",
        "EmpArtifact",
        "FoamArtifact",
        "GasArtifact",
        "IgniteArtifact",
        "KnockArtifact",
        "LightFlickerArtifact",
        "PhasingArtifact",
        "PolyOthersArtifact",
        "PortalArtifact",
        "RandomInstrumentArtifact",
        "RandomTeleportArtifact",
        "ShuffleArtifact",
        "SpawnArtifact",
        "TelepathicArtifact",
        "TemperatureArtifact",
        "ThrowArtifact",
        "TraversalDistorter",
        "TriggerArtifact",
    };

    // Triad: XenoArtifact's node graph, reset as one when a node it names is missing from the file.
    private static readonly string[] ArtifactGraphFields =
    {
        "nodeVertices",
        "nodeAdjacencyMatrix",
        "cachedActiveNodes",
        "cachedSegments",
    };

    public static void SanitizeShipSaveNode(MappingDataNode root, IPrototypeManager prototypeManager,
        IReadOnlySet<string>? preservedContents = null)
    {
        // Keep serialized nullspace empty so ship exports stay scoped to the grid payload.
        try
        {
            root["nullspace"] = new SequenceDataNode();
        }
        catch
        {
            // Best effort: if nullspace cannot be overwritten, continue with entity-level sanitation.
        }

        if (!root.TryGet("entities", out SequenceDataNode? protoSeq) || protoSeq == null)
            return;

        // Track entity UIDs removed during sanitation so we can prune stale container/storage references.
        var removedEntityUids = new HashSet<string>(StringComparer.Ordinal);
        var blockedContainedImplantEntityUids = CollectBlockedContainedImplantEntityUids(protoSeq);

        foreach (var protoNode in protoSeq)
        {
            if (protoNode is not MappingDataNode protoMap)
                continue;

            if (!protoMap.TryGet("entities", out SequenceDataNode? entitiesSeq) || entitiesSeq == null)
                continue;

            for (var i = 0; i < entitiesSeq.Count; i++)
            {
                if (entitiesSeq[i] is not MappingDataNode entMap)
                    continue;

                // The save system supplies only descendants of persistent password safes.
                var preserveContents = entMap.TryGet("uid", out ValueDataNode? entityUid)
                    && preservedContents?.Contains(entityUid.Value) == true;

                // Remove runtime-only map flags from exported entities.
                entMap.Remove("mapInit");
                entMap.Remove("paused");

                var hasProtoGroup = false;
                var allowFillComponents = false;
                HashSet<string>? protoMissing = null;
                var dropByPrototypeComponent = false;
                EntityPrototype? entityProto = null;

                if (protoMap.TryGet("proto", out ValueDataNode? protoIdNode) && protoIdNode != null)
                {
                    hasProtoGroup = true;
                    var protoId = protoIdNode.Value;
                    allowFillComponents = FillComponentWhitelistPrototypes.Contains(protoId);

                    if (!preserveContents && FilteredPrototypes.Contains(protoId))
                    {
                        if (entMap.TryGet("uid", out ValueDataNode? removedUidNode) && removedUidNode != null && !removedUidNode.IsNull)
                            removedEntityUids.Add(removedUidNode.Value);

                        entitiesSeq.RemoveAt(i);
                        i--;
                        continue;
                    }

                    if (prototypeManager.TryIndex<EntityPrototype>(protoId, out var proto))
                    {
                        entityProto = proto;

                        foreach (var componentName in FilteredEntityByComponentTypes)
                        {
                            if (preserveContents)
                                break;
                            if (!proto.Components.ContainsKey(componentName))
                                continue;

                            if (ComponentExclusionExceptions.TryGetValue(componentName, out var exceptionComponent)
                                && proto.Components.ContainsKey(exceptionComponent))
                                continue;

                            dropByPrototypeComponent = true;
                            break;
                        }

                        if (!allowFillComponents)
                        {
                            foreach (var name in FillComponentTypes)
                            {
                                if (!proto.Components.ContainsKey(name))
                                    continue;

                                protoMissing ??= new HashSet<string>(StringComparer.Ordinal);
                                protoMissing.Add(name);
                            }
                        }
                    }
                }

                if (!entMap.TryGet("components", out SequenceDataNode? comps) || comps == null)
                {
                    if (entMap.TryGet("uid", out ValueDataNode? removedUidNode) && removedUidNode != null && !removedUidNode.IsNull)
                        removedEntityUids.Add(removedUidNode.Value);

                    entitiesSeq.RemoveAt(i);
                    i--;
                    continue;
                }

                // Remove implanters containing blocked implant entities.
                var isImplanter = entityProto?.Components.ContainsKey("Implanter") == true || HasComponentNode(comps, "Implanter");
                if (!preserveContents && isImplanter && HasBlockedContainedImplant(entMap, blockedContainedImplantEntityUids))
                {
                    if (entMap.TryGet("uid", out ValueDataNode? removedUidNode) && removedUidNode != null && !removedUidNode.IsNull)
                        removedEntityUids.Add(removedUidNode.Value);

                    entitiesSeq.RemoveAt(i);
                    i--;
                    continue;
                }

                var dropByComponent = false;
                foreach (var c in comps)
                {
                    if (preserveContents)
                        break;
                    if (c is not MappingDataNode cm)
                        continue;

                    if (!cm.TryGet("type", out ValueDataNode? t) || t == null)
                        continue;

                    if (!FilteredEntityByComponentTypes.Contains(t.Value))
                        continue;

                    if (ComponentExclusionExceptions.TryGetValue(t.Value, out var exceptionComponent)
                        && (HasComponentNode(comps, exceptionComponent)
                            || entityProto?.Components.ContainsKey(exceptionComponent) == true))
                        continue;

                    dropByComponent = true;
                    break;
                }

                if (dropByComponent)
                {
                    if (entMap.TryGet("uid", out ValueDataNode? removedUidNode) && removedUidNode != null && !removedUidNode.IsNull)
                        removedEntityUids.Add(removedUidNode.Value);

                    entitiesSeq.RemoveAt(i);
                    i--;
                    continue;
                }

                if (dropByPrototypeComponent)
                {
                    if (entMap.TryGet("uid", out ValueDataNode? removedUidNode) && removedUidNode != null && !removedUidNode.IsNull)
                        removedEntityUids.Add(removedUidNode.Value);

                    entitiesSeq.RemoveAt(i);
                    i--;
                    continue;
                }

                // Grid root gets slightly different Transform sanitation.
                var hasMapGrid = false;
                var compsNotNull = comps;
                // Cameras configured after construction keep their selected frequencies.
                // Addresses and references to last round's devices are still regenerated.
                var preserveCameraNetwork = new[] { "SurveillanceCamera", "SurveillanceCameraRouter", "SurveillanceCameraMonitor" }
                    .Any(name => entityProto?.Components.ContainsKey(name) == true || HasComponentNode(compsNotNull, name));
                var paintStylePrototype = GetPaintStylePrototype(compsNotNull);

                foreach (var c in compsNotNull)
                {
                    if (c is MappingDataNode cm && cm.TryGet("type", out ValueDataNode? t) && t != null && t.Value == "MapGrid")
                    {
                        hasMapGrid = true;
                        break;
                    }
                }

                // Build sanitized component list for this entity.
                var newComps = new SequenceDataNode();
                var removedFromPrototype = hasProtoGroup ? new HashSet<string>(StringComparer.Ordinal) : null;

                foreach (var compNode in compsNotNull)
                {
                    if (compNode is not MappingDataNode compMap)
                        continue;

                    if (!compMap.TryGet("type", out ValueDataNode? typeNode) || typeNode == null)
                    {
                        newComps.Add(compMap);
                        continue;
                    }

                    var typeName = typeNode.Value;

                    if (typeName == "UseDelay")
                        ResetUseDelayTimers(compMap);

                    if (typeName == "AccessReader")
                    {
                        // Department access persists; station records refer to the old round.
                        compMap["accessKeys"] = new SequenceDataNode();
                        compMap["accessLog"] = new SequenceDataNode();
                    }

                    if (typeName == "StationBoundObject")
                        ResetStationBinding(compMap);

                    if ((FilteredTypes.Contains(typeName)
                            && !(preserveCameraNetwork && typeName is "DeviceNetwork" or "DeviceNetworkComponent"))
                        || (!allowFillComponents && FillComponentTypes.Contains(typeName)))
                    {
                        if (allowFillComponents && FillComponentTypes.Contains(typeName))
                        {
                            newComps.Add(compMap);
                            continue;
                        }

                        if (FillComponentTypes.Contains(typeName))
                            removedFromPrototype?.Add(typeName);

                        continue;
                    }

                    if (typeName == "Transform" && hasMapGrid)
                        compMap.Remove("rot");

                    if (typeName == "Appearance" && paintStylePrototype != null)
                        ApplyPaintStyleToAppearance(compMap, paintStylePrototype);

                    if (typeName == "SpreaderGrid")
                    {
                        compMap.Remove("updateAccumulator");
                        compMap.Remove("UpdateAccumulator");
                    }

                    if (typeName == "VendingMachine")
                    {
                        compMap.Remove("Inventory");
                        compMap.Remove("EmaggedInventory");
                        compMap.Remove("ContrabandInventory");
                        compMap.Remove("Contraband");
                        compMap.Remove("EjectEnd");
                        compMap.Remove("DenyEnd");
                        compMap.Remove("DispenseOnHitEnd");
                        compMap.Remove("NextEmpEject");
                        compMap.Remove("EjectRandomCounter");
                    }

                    if (typeName == "ResearchServer")
                    {
                        // Keep earned research points, but never export a stale ticking deadline.
                        compMap.Remove("nextUpdateTime");
                        compMap.Remove("NextUpdateTime");
                        compMap.Remove("pointsPerSecond");
                        compMap.Remove("PointsPerSecond");
                    }

                    if (typeName == "TechnologyDatabase" && entityProto?.Components.ContainsKey("ResearchServer") != true
                        && !HasComponentNode(comps, "ResearchServer"))
                    {
                        compMap.Remove("unlockedTechnologies");
                        compMap.Remove("UnlockedTechnologies");
                        compMap.Remove("unlockedRecipes");
                        compMap.Remove("UnlockedRecipes");
                        compMap.Remove("currentTechnologyCards");
                        compMap.Remove("CurrentTechnologyCards");
                        compMap.Remove("mainDiscipline");
                        compMap.Remove("MainDiscipline");
                    }

                    if (typeName == "Battery" && !preserveContents)
                    {
                        compMap["currentCharge"] = new ValueDataNode("0");
                        compMap["CurrentCharge"] = new ValueDataNode("0");
                    }

                    if (typeName == "DeviceNetwork")
                    {
                        compMap["address"] = new ValueDataNode(string.Empty);
                        compMap["customAddress"] = new ValueDataNode("false");
                        compMap["deviceLists"] = new SequenceDataNode();
                        compMap["configurators"] = new SequenceDataNode();
                        compMap.Remove("devices");
                        compMap.Remove("Devices");
                    }

                    if (typeName == "Solution")
                    {
                        if (compMap.TryGetValue("solution", out var solutionNode)
                            && solutionNode is MappingDataNode solutionMap
                            && solutionMap.TryGetValue("name", out var nameNode)
                            && nameNode is ValueDataNode nameValue
                            && nameValue.Value == "buffer")
                        {
                            solutionMap["canReact"] = new ValueDataNode("false");
                        }
                    }

                    if (typeName == "AmeController")
                    {
                        // The next round has its own clock and rebuilds the AME node group on startup.
                        compMap.Remove("lastUpdate");
                        compMap.Remove("nextUpdate");
                        compMap.Remove("injecting");
                    }

                    if (typeName == "ChameleonClothing")
                        compMap.Remove("nextEmpChange");

                    if (typeName == "ReagentDispenser")
                    {
                        compMap.Remove("storageSlots");
                        compMap.Remove("storageSlotIds");
                        compMap.Remove("autoLabel");
                    }

                    newComps.Add(compMap);
                }

                // If SprayPainted exists without Appearance, synthesize Appearance so paint style persists in saves.
                if (paintStylePrototype != null && !HasComponentNode(newComps, "Appearance"))
                {
                    var appearanceComp = new MappingDataNode
                    {
                        ["type"] = new ValueDataNode("Appearance")
                    };

                    ApplyPaintStyleToAppearance(appearanceComp, paintStylePrototype);
                    newComps.Add(appearanceComp);
                }

                if ((removedFromPrototype != null && removedFromPrototype.Count > 0) || (protoMissing != null && protoMissing.Count > 0))
                {
                    var existingMissing = new HashSet<string>(StringComparer.Ordinal);
                    if (entMap.TryGet("missingComponents", out SequenceDataNode? missingNode) && missingNode != null)
                    {
                        foreach (var missing in missingNode)
                        {
                            if (missing is ValueDataNode value)
                                existingMissing.Add(value.Value);
                        }
                    }

                    var mergedSet = new HashSet<string>(existingMissing, StringComparer.Ordinal);
                    if (removedFromPrototype != null)
                    {
                        foreach (var name in removedFromPrototype)
                            mergedSet.Add(name);
                    }

                    if (protoMissing != null)
                    {
                        foreach (var name in protoMissing)
                            mergedSet.Add(name);
                    }

                    if (allowFillComponents)
                    {
                        foreach (var name in FillComponentTypes)
                            mergedSet.Remove(name);
                    }

                    if (mergedSet.Count > 0)
                    {
                        var mergedMissing = new SequenceDataNode();
                        foreach (var name in mergedSet)
                            mergedMissing.Add(new ValueDataNode(name));

                        entMap["missingComponents"] = mergedMissing;
                    }
                }

                if (newComps.Count > 0)
                {
                    entMap["components"] = newComps;
                }
                else
                {
                    if (entMap.TryGet("uid", out ValueDataNode? removedUidNode) && removedUidNode != null && !removedUidNode.IsNull)
                        removedEntityUids.Add(removedUidNode.Value);

                    entitiesSeq.RemoveAt(i);
                    i--;
                }
            }
        }

        ResetSavedPinpointers(protoSeq, prototypeManager);
        ResetSavedEquipmentActions(protoSeq);
        // Final pass: remove stale container/storage references to entities dropped above.
        PruneContainerReferencesToRemovedEntities(protoSeq, removedEntityUids);
    }

    /// <summary>
    /// Strips stale nodes from a ship file on its way in: entities of removed legacy prototypes,
    /// component nodes of removed legacy component types, the node graph and unlock session of an
    /// artifact whose nodes are missing, and dangling entity references. Returns how many nodes were
    /// removed.
    /// </summary>
    // Triad: the save-side prune only protects ships saved after it shipped, and there is no backlog we
    // can migrate: ship files live on the player's machine and are handed back to us at load time, so a
    // ship last saved before that fix keeps its dead uids until its owner saves it again. Files months
    // old are still being loaded. Running the same prune inbound covers them, and a file saved by the
    // current build has nothing left to remove, so this returns 0 and changes nothing.
    //
    // The prune's dangling test is "uid is not present in this file", which already covers the literal
    // 'invalid' the writer emits for a reference it could not resolve, since that is never a uid the
    // file defines. Nothing removed here was reachable: the deserializer resolves both cases to
    // EntityUid.Invalid regardless, it just logs an error per occurrence on the way.
    //
    // The legacy strip runs first so the uids of dropped legacy entities feed the same prune, clearing
    // the container slots that held them (a legacy artifact's grant action sits in its 'actions'
    // container). Prototype RENAMES are deliberately not handled here: triad_migration.yml applies
    // them inside the engine's deserializer, for this path and every other map load alike.
    public static int ScrubShipLoadNode(MappingDataNode root, IPrototypeManager? prototypeManager = null)
    {
        if (!root.TryGet("entities", out SequenceDataNode? protoSeq) || protoSeq == null)
            return 0;

        // Older ship saves marked UserInterface as missing on every entity. Restore prototype-provided
        // interfaces so storage, gas tank, and other bound UIs work after loading those existing saves.
        var scrubbed = RestoreFilteredUserInterfaces(protoSeq);
        scrubbed += ClearSavedStationRecordKeys(protoSeq);
        scrubbed += ResetSavedPinpointers(protoSeq, prototypeManager);
        scrubbed += ResetSavedUseDelays(protoSeq);
        scrubbed += ResetSavedEquipmentActions(protoSeq);
        var removedEntityUids = new HashSet<string>(StringComparer.Ordinal);
        scrubbed += StripLegacyRemovedNodes(protoSeq, removedEntityUids);
        scrubbed += ResetArtifactGraphsNamingMissingNodes(protoSeq); // Triad
        return scrubbed + PruneContainerReferencesToRemovedEntities(protoSeq, removedEntityUids);
    }

    /// <summary>
    /// Writes explicit overrides for pinpointer targets, including targets inherited from prototypes.
    /// Drops tracking markers from entities that were linked to a pinpointer before the save.
    /// </summary>
    private static int ResetSavedPinpointers(SequenceDataNode protoSeq, IPrototypeManager? prototypeManager)
    {
        var reset = 0;
        foreach (var groupNode in protoSeq)
        {
            if (groupNode is not MappingDataNode group
                || !group.TryGet("entities", out SequenceDataNode? entities) || entities == null)
                continue;

            EntityPrototype? prototype = null;
            if (group.TryGet("proto", out ValueDataNode? protoId) && protoId is { IsNull: false })
                prototypeManager?.TryIndex<EntityPrototype>(protoId.Value, out prototype);
            var inheritsPinpointer = prototype?.Components.ContainsKey("Pinpointer") == true;
            var inheritsTrackingMarker = prototype?.Components.ContainsKey("PinpointerTarget") == true;

            foreach (var entityNode in entities)
            {
                if (entityNode is not MappingDataNode entity)
                    continue;

                entity.TryGet("components", out SequenceDataNode? components);
                entity.TryGet("missingComponents", out SequenceDataNode? missing);
                var trackingIndex = components == null ? -1 : FindComponentIndex(components, "PinpointerTarget");
                if (trackingIndex >= 0)
                {
                    components!.RemoveAt(trackingIndex);
                    reset++;
                }

                if (inheritsTrackingMarker && !IsMissing(missing, "PinpointerTarget"))
                {
                    if (missing == null)
                        entity["missingComponents"] = missing = new SequenceDataNode();
                    missing.Add(new ValueDataNode("PinpointerTarget"));
                    reset++;
                }

                var pinpointerIndex = components == null ? -1 : FindComponentIndex(components, "Pinpointer");
                if (pinpointerIndex < 0 && (!inheritsPinpointer || IsMissing(missing, "Pinpointer")))
                    continue;

                MappingDataNode pinpointer;
                if (pinpointerIndex >= 0)
                {
                    pinpointer = (MappingDataNode)components![pinpointerIndex];
                }
                else
                {
                    if (components == null)
                        entity["components"] = components = new SequenceDataNode();
                    pinpointer = new MappingDataNode { { "type", new ValueDataNode("Pinpointer") } };
                    components.Add(pinpointer);
                }

                if (pinpointer.TryGet("component", out ValueDataNode? target) && target is { IsNull: true }
                    && pinpointer.TryGet("targetName", out ValueDataNode? name) && name is { IsNull: true }
                    && pinpointer.TryGet("canRetarget", out ValueDataNode? canRetarget) && canRetarget?.Value == "true"
                    && pinpointer.TryGet("updateTargetName", out ValueDataNode? updateName) && updateName?.Value == "true")
                    continue;

                pinpointer["component"] = ValueDataNode.Null();
                pinpointer["targetName"] = ValueDataNode.Null();
                pinpointer["canRetarget"] = new ValueDataNode("true");
                pinpointer["updateTargetName"] = new ValueDataNode("true");
                reset++;
            }
        }

        return reset;

        static bool IsMissing(SequenceDataNode? missing, string component)
            => missing?.Any(node => node is ValueDataNode value && value.Value == component) == true;
    }

    private static int ResetSavedEquipmentActions(SequenceDataNode protoSeq)
    {
        // Equipment toggles and borg module selection use Action.cooldown, separately from UseDelay.
        // Their short anti-spam timers must not carry old-round deadlines into storage.
        // Other abilities retain their cooldowns.
        var equipmentActions = new HashSet<string>(StringComparer.Ordinal);
        var savedUids = new HashSet<string>(StringComparer.Ordinal);
        var savedEntities = new List<(string Prototype, MappingDataNode Entity, SequenceDataNode Components)>();
        foreach (var group in protoSeq)
        {
            if (group is not MappingDataNode prototype
                || !prototype.TryGet("entities", out SequenceDataNode? entities) || entities == null)
                continue;
            var prototypeId = prototype.TryGet("proto", out ValueDataNode? id) ? id?.Value ?? "" : "";
            foreach (var node in entities)
            {
                if (node is not MappingDataNode entity)
                    continue;
                if (entity.TryGet("uid", out ValueDataNode? savedUid) && savedUid != null)
                    savedUids.Add(savedUid.Value);
                if (!entity.TryGet("components", out SequenceDataNode? components) || components == null)
                    continue;
                savedEntities.Add((prototypeId, entity, components));
                foreach (var entry in components)
                {
                    if (entry is not MappingDataNode component
                        || !component.TryGet("type", out ValueDataNode? type))
                        continue;
                    ReadOnlySpan<string> actionFields = type?.Value switch
                    {
                        "ToggleableClothing" => ["actionEntity"],
                        "GasTank" or "UnpoweredFlashlight" => ["toggleActionEntity"],
                        "HandheldLight" => ["toggleActionEntity", "selfToggleActionEntity"],
                        "SelectableBorgModule" => ["moduleSwapActionEntity"],
                        _ => [],
                    };
                    foreach (var actionField in actionFields)
                    {
                        if (component.TryGet(actionField, out ValueDataNode? action) && action != null && !action.IsNull)
                            equipmentActions.Add(action.Value);
                    }
                }
            }
        }

        var reset = 0;
        foreach (var (prototype, entity, components) in savedEntities)
        {
            // A stored module must not remain "installed" into a borg outside this snapshot.
            // Repair these references for deposit storage too, which skips ship cargo filtering.
            foreach (var entry in components)
            {
                if (entry is not MappingDataNode component || !component.TryGet("type", out ValueDataNode? type))
                    continue;
                var field = type?.Value switch
                {
                    "BorgModule" => "installedEntity",
                    "SelectableBorgModule" => "moduleSwapActionEntity",
                    _ => null,
                };
                if (field != null && component.TryGet(field, out ValueDataNode? target)
                    && target != null && !target.IsNull && !savedUids.Contains(target.Value))
                {
                    component[field] = ValueDataNode.Null();
                    reset++;
                }
            }
            if (prototype != "ActionToggleSuitPiece" && prototype != "ActionToggleInternals" && prototype != "ActionBorgSwapModule"
                && (!entity.TryGet("uid", out ValueDataNode? uid) || uid == null || !equipmentActions.Contains(uid.Value)))
                continue;
            foreach (var entry in components)
            {
                if (entry is not MappingDataNode component
                    || !component.TryGet("type", out ValueDataNode? type) || type?.Value != "Action")
                    continue;
                foreach (var field in new[] { "cooldown", "attachedEntity" })
                {
                    if (!component.TryGetValue(field, out var value)
                        || value is ValueDataNode { IsNull: true })
                        continue;
                    // An item's self action belongs to the item itself, not to its former wearer.
                    if (field == "attachedEntity" && value is ValueDataNode attached
                        && attached.Value != "invalid"
                        && component.TryGet("container", out ValueDataNode? container) && attached.Value == container?.Value)
                        continue;
                    // Keep useDelay and the provider. The new wearer gets the existing button on equip.
                    component[field] = ValueDataNode.Null();
                    reset++;
                }
            }
        }
        return reset;
    }

    // Older saves included UseDelayInfo timestamps from the previous simulation clock.
    // Keep each delay's length and ID when cleaning up those snapshots.
    private static int ResetUseDelayTimers(MappingDataNode component)
    {
        if (!component.TryGet("delays", out MappingDataNode? delays) || delays == null)
            return 0;

        var reset = 0;
        foreach (var (_, entry) in delays)
        {
            if (entry is not MappingDataNode delay)
                continue;
            foreach (var field in new[] { "startTime", "endTime" })
            {
                if (!delay.ContainsKey(field))
                    continue;
                delay.Remove(field);
                reset++;
            }
        }
        return reset;
    }

    private static int ResetSavedUseDelays(SequenceDataNode protoSeq)
    {
        var reset = 0;
        foreach (var group in protoSeq)
        {
            if (group is not MappingDataNode prototype
                || !prototype.TryGet("entities", out SequenceDataNode? entities) || entities == null)
                continue;
            foreach (var node in entities)
            {
                if (node is not MappingDataNode entity
                    || !entity.TryGet("components", out SequenceDataNode? components) || components == null)
                    continue;
                foreach (var entry in components)
                {
                    if (entry is MappingDataNode component
                        && component.TryGet("type", out ValueDataNode? type) && type?.Value == "UseDelay")
                        reset += ResetUseDelayTimers(component);
                }
            }
        }
        return reset;
    }

    private static int RestoreFilteredUserInterfaces(SequenceDataNode protoSeq)
    {
        var restored = 0;
        foreach (var protoNode in protoSeq)
        {
            if (protoNode is not MappingDataNode protoMap
                || !protoMap.TryGet("entities", out SequenceDataNode? entities) || entities == null)
                continue;

            foreach (var entityNode in entities)
            {
                if (entityNode is not MappingDataNode entity
                    || !entity.TryGet("missingComponents", out SequenceDataNode? missing) || missing == null)
                    continue;

                for (var i = missing.Count - 1; i >= 0; i--)
                {
                    if (missing[i] is not ValueDataNode value || value.Value != "UserInterface")
                        continue;

                    missing.RemoveAt(i);
                    restored++;
                }

                if (missing.Count == 0)
                    entity.Remove("missingComponents");
            }
        }

        return restored;
    }

    private static int ClearSavedStationRecordKeys(SequenceDataNode protoSeq)
    {
        var restored = 0;
        foreach (var protoNode in protoSeq)
        {
            if (protoNode is not MappingDataNode protoMap
                || !protoMap.TryGet("entities", out SequenceDataNode? entities) || entities == null)
                continue;

            foreach (var entityNode in entities)
            {
                if (entityNode is not MappingDataNode entity
                    || !entity.TryGet("components", out SequenceDataNode? components) || components == null)
                    continue;

                foreach (var componentNode in components)
                {
                    if (componentNode is not MappingDataNode component
                        || !component.TryGet("type", out ValueDataNode? type) || type?.Value != "AccessReader"
                        || !component.TryGet("accessKeys", out SequenceDataNode? keys) || keys == null || keys.Count == 0)
                        continue;

                    // These keys include a station EntityUid and a record number. Neither remains
                    // valid across server restarts, even if an unrelated entity reuses that UID.
                    component["accessKeys"] = new SequenceDataNode();
                    restored++;
                }
            }
        }

        return restored;
    }

    /// <summary>
    /// Removes whole entity groups whose prototype no longer exists and component nodes whose type no
    /// longer exists, collecting the removed entities' uids so the caller can prune references to
    /// them. Returns how many nodes were removed.
    /// </summary>
    private static int StripLegacyRemovedNodes(SequenceDataNode protoSeq, HashSet<string> removedEntityUids)
    {
        var scrubbed = 0;

        for (var protoIdx = protoSeq.Count - 1; protoIdx >= 0; protoIdx--)
        {
            if (protoSeq[protoIdx] is not MappingDataNode protoMap)
                continue;

            if (!protoMap.TryGet("entities", out SequenceDataNode? entitiesSeq) || entitiesSeq == null)
                continue;

            if (protoMap.TryGet("proto", out ValueDataNode? protoIdNode)
                && protoIdNode != null
                && !protoIdNode.IsNull
                && LegacyRemovedEntityPrototypes.Contains(protoIdNode.Value))
            {
                foreach (var entityNode in entitiesSeq)
                {
                    if (entityNode is MappingDataNode entMap
                        && entMap.TryGet("uid", out ValueDataNode? uidNode)
                        && uidNode != null
                        && !uidNode.IsNull)
                    {
                        removedEntityUids.Add(uidNode.Value);
                    }

                    scrubbed++;
                }

                protoSeq.RemoveAt(protoIdx);
                continue;
            }

            foreach (var entityNode in entitiesSeq)
            {
                if (entityNode is not MappingDataNode entMap)
                    continue;

                if (!entMap.TryGet("components", out SequenceDataNode? comps) || comps == null)
                    continue;

                for (var compIdx = comps.Count - 1; compIdx >= 0; compIdx--)
                {
                    if (comps[compIdx] is not MappingDataNode compMap)
                        continue;

                    if (!compMap.TryGet("type", out ValueDataNode? typeNode) || typeNode == null)
                        continue;

                    if (typeNode.Value == "StationBoundObject" && ResetStationBinding(compMap))
                        scrubbed++;

                    if (!LegacyRemovedComponentTypes.Contains(typeNode.Value))
                        continue;

                    comps.RemoveAt(compIdx);
                    scrubbed++;
                }
            }
        }

        return scrubbed;
    }

    // Triad: artifact graph reset
    /// <summary>
    /// Resets the node graph of every artifact whose <c>nodeVertices</c> names an entity missing from
    /// the file, and drops its unlock session, so the artifact loads owing a fresh graph. A slot naming
    /// no node makes the unlock pass throw on every tick. Returns how many nodes were removed.
    /// </summary>
    private static int ResetArtifactGraphsNamingMissingNodes(SequenceDataNode protoSeq)
    {
        var present = CollectPresentEntityUids(protoSeq);
        var scrubbed = 0;

        foreach (var protoNode in protoSeq)
        {
            if (protoNode is not MappingDataNode protoMap
                || !protoMap.TryGet("entities", out SequenceDataNode? entitiesSeq)
                || entitiesSeq == null)
                continue;

            foreach (var entityNode in entitiesSeq)
            {
                if (entityNode is not MappingDataNode entMap
                    || !entMap.TryGet("components", out SequenceDataNode? comps)
                    || comps == null)
                    continue;

                var artifactIdx = FindComponentIndex(comps, "XenoArtifact");
                if (artifactIdx < 0
                    || comps[artifactIdx] is not MappingDataNode artifact
                    || !NamesMissingEntity(artifact, "nodeVertices", present))
                    continue;

                foreach (var field in ArtifactGraphFields)
                {
                    if (artifact.Remove(field))
                        scrubbed++;
                }

                artifact["isGenerationRequired"] = new ValueDataNode("True");

                var unlockingIdx = FindComponentIndex(comps, "XenoArtifactUnlocking");
                if (unlockingIdx >= 0)
                {
                    comps.RemoveAt(unlockingIdx);
                    scrubbed++;
                }
            }
        }

        return scrubbed;
    }

    private static int FindComponentIndex(SequenceDataNode components, string componentType)
    {
        for (var i = 0; i < components.Count; i++)
        {
            if (components[i] is MappingDataNode compMap
                && compMap.TryGet("type", out ValueDataNode? typeNode)
                && typeNode != null
                && typeNode.Value == componentType)
                return i;
        }

        return -1;
    }

    private static bool NamesMissingEntity(MappingDataNode compMap, string field, HashSet<string> present)
    {
        if (!compMap.TryGet(field, out SequenceDataNode? seq) || seq == null)
            return false;

        foreach (var entry in seq)
        {
            if (entry is ValueDataNode value && !value.IsNull && !present.Contains(value.Value))
                return true;
        }

        return false;
    }
    // End Triad

    /// <summary>
    /// Parses a ship file, strips removed legacy entities and components, the node graph of an artifact
    /// whose nodes are missing, and dangling entity references, and re-emits it. Returns the text
    /// unchanged when there is nothing to remove or when it cannot be parsed.
    /// </summary>
    public static string ScrubShipLoadYaml(string yaml, out int scrubbed, IPrototypeManager? prototypeManager = null)
        => RewriteStoredYaml(yaml, root => ScrubShipLoadNode(root, prototypeManager), out scrubbed);

    /// <summary>
    /// Clears transient item timers and pinpointer targets without ship-specific content filtering.
    /// Applied on both write and read so existing database records are repaired as well.
    /// </summary>
    public static string ScrubStoredItemYaml(string yaml, out int scrubbed,
        Func<MappingDataNode, int>? updateMetadata = null, IPrototypeManager? prototypeManager = null)
        => RewriteStoredYaml(yaml, root =>
        {
            if (!root.TryGet("entities", out SequenceDataNode? entities) || entities == null)
                return 0;
            return ResetSavedPinpointers(entities, prototypeManager) + ResetSavedUseDelays(entities) + ResetSavedEquipmentActions(entities) +
                PruneContainerReferencesToRemovedEntities(entities, new HashSet<string>()) + (updateMetadata?.Invoke(root) ?? 0);
        }, out scrubbed);

    private static string RewriteStoredYaml(string yaml, Func<MappingDataNode, int> scrub, out int scrubbed)
    {
        scrubbed = 0;

        try
        {
            using var reader = new StringReader(yaml);

            DataNode? parsed = null;
            var documents = 0;
            foreach (var document in DataNodeParser.ParseYamlStream(reader))
            {
                parsed = document.Root;
                // Ship files are single-document. Anything else is a shape this never produced, so
                // leave it for the loader to deal with rather than re-emitting a guess at it.
                if (++documents > 1)
                    return yaml;
            }

            if (documents != 1 || parsed is not MappingDataNode root)
                return yaml;

            scrubbed = scrub(root);
            if (scrubbed == 0)
                return yaml;

            using var writer = new StringWriter();
            var stream = new YamlStream { new YamlDocument(root.ToYaml()) };
            stream.Save(new YamlMappingFix(new Emitter(writer)), false);
            return writer.ToString();
        }
        catch
        {
            // A ship the owner cannot load is far worse than the log noise this removes, so any parse
            // or emit failure hands the loader the original text and gives up on the scrub.
            scrubbed = 0;
            return yaml;
        }
    }

    private static string? GetPaintStylePrototype(SequenceDataNode components)
    {
        foreach (var compNode in components)
        {
            if (compNode is not MappingDataNode compMap)
                continue;

            if (!compMap.TryGet("type", out ValueDataNode? typeNode) || typeNode == null || typeNode.Value != "SprayPainted")
                continue;

            if (!compMap.TryGet("paintedPrototype", out ValueDataNode? styleNode) || styleNode == null)
                continue;

            if (!string.IsNullOrWhiteSpace(styleNode.Value))
                return styleNode.Value;
        }

        return null;
    }

    private static bool HasComponentNode(SequenceDataNode components, string componentType)
    {
        foreach (var compNode in components)
        {
            if (compNode is not MappingDataNode compMap)
                continue;

            if (!compMap.TryGet("type", out ValueDataNode? typeNode) || typeNode == null)
                continue;

            if (typeNode.Value == componentType)
                return true;
        }

        return false;
    }

    private static HashSet<string> CollectBlockedContainedImplantEntityUids(SequenceDataNode protoSeq)
    {
        // Resolve concrete entity UIDs for blocked implant prototypes so implanter checks are cheap per entity.
        var blockedImplantUids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var protoNode in protoSeq)
        {
            if (protoNode is not MappingDataNode protoMap)
                continue;

            if (!protoMap.TryGet("entities", out SequenceDataNode? entitiesSeq) || entitiesSeq == null)
                continue;

            var protoIsBlockedImplant = false;
            if (protoMap.TryGet("proto", out ValueDataNode? protoIdNode)
                && protoIdNode != null
                && !protoIdNode.IsNull)
            {
                protoIsBlockedImplant = BlockedContainedImplantPrototypes.Contains(protoIdNode.Value);
            }

            foreach (var entityNode in entitiesSeq)
            {
                if (entityNode is not MappingDataNode entMap)
                    continue;

                if (!entMap.TryGet("uid", out ValueDataNode? uidNode) || uidNode == null || uidNode.IsNull)
                    continue;

                if (protoIsBlockedImplant)
                    blockedImplantUids.Add(uidNode.Value);
            }
        }

        return blockedImplantUids;
    }

    private static bool HasBlockedContainedImplant(MappingDataNode entMap, HashSet<string> blockedContainedImplantEntityUids)
    {
        if (blockedContainedImplantEntityUids.Count == 0)
            return false;

        if (!entMap.TryGet("components", out SequenceDataNode? components) || components == null)
            return false;

        foreach (var compNode in components)
        {
            if (compNode is not MappingDataNode compMap)
                continue;

            if (!compMap.TryGet("type", out ValueDataNode? typeNode) || typeNode == null || typeNode.Value != "ContainerContainer")
                continue;

            if (!compMap.TryGet("containers", out MappingDataNode? containersMap) || containersMap == null)
                continue;

            if (!containersMap.TryGet("implanter_slot", out MappingDataNode? slotMap) || slotMap == null)
                continue;

            if (slotMap.TryGet("ent", out ValueDataNode? entNode) && entNode != null && !entNode.IsNull && blockedContainedImplantEntityUids.Contains(entNode.Value))
                return true;

            if (!slotMap.TryGet("ents", out SequenceDataNode? entsNode) || entsNode == null)
                continue;

            foreach (var entry in entsNode)
            {
                if (entry is not ValueDataNode valueNode || valueNode.IsNull)
                    continue;

                if (blockedContainedImplantEntityUids.Contains(valueNode.Value))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Drops dangling entries from a serialized sequence of entity uids. Returns how many were dropped.
    /// </summary>
    private static int PruneUidSequence(MappingDataNode compMap, string field, Func<string, bool> isDangling)
    {
        if (!compMap.TryGet(field, out SequenceDataNode? seq) || seq == null)
            return 0;

        var pruned = 0;
        for (var idx = seq.Count - 1; idx >= 0; idx--)
        {
            if (seq[idx] is ValueDataNode entry && !entry.IsNull && isDangling(entry.Value))
            {
                seq.RemoveAt(idx);
                pruned++;
            }
        }

        return pruned;
    }

    /// <summary>
    /// Collects every entity uid that actually survives into the exported file.
    /// </summary>
    private static HashSet<string> CollectPresentEntityUids(SequenceDataNode protoSeq)
    {
        var present = new HashSet<string>(StringComparer.Ordinal);

        foreach (var protoNode in protoSeq)
        {
            if (protoNode is not MappingDataNode protoMap)
                continue;

            if (!protoMap.TryGet("entities", out SequenceDataNode? entitiesSeq) || entitiesSeq == null)
                continue;

            foreach (var entityNode in entitiesSeq)
            {
                if (entityNode is MappingDataNode entMap
                    && entMap.TryGet("uid", out ValueDataNode? uidNode)
                    && uidNode != null
                    && !uidNode.IsNull)
                {
                    present.Add(uidNode.Value);
                }
            }
        }

        return present;
    }

    private static int PruneContainerReferencesToRemovedEntities(SequenceDataNode protoSeq, HashSet<string> removedEntityUids)
    {
        var scrubbed = 0;

        // Triad: this used to prune only what the sanitizer itself dropped, which missed the larger
        // half of the problem. Most dangling references point at something that was never a candidate
        // for the file at all: the station a console is registered to, the mob whose container held an
        // action entity, an audio stream, a grid on the other side of the sector. Asking "is this uid
        // in the finished file" covers both cases at once, and the removed set is a subset of it.
        var presentUids = CollectPresentEntityUids(protoSeq);

        // The removed set is already a subset of "not present", since dropping an entity takes its uid
        // entry with it. It stays in the check so the sanitizer's own removals remain explicit rather
        // than depending on that reasoning holding for every future removal path.
        bool IsDangling(string uid) => removedEntityUids.Contains(uid) || !presentUids.Contains(uid);

        // Remove dangling references from both ContainerContainer and Storage serialized structures.
        foreach (var protoNode in protoSeq)
        {
            if (protoNode is not MappingDataNode protoMap)
                continue;

            if (!protoMap.TryGet("entities", out SequenceDataNode? entitiesSeq) || entitiesSeq == null)
                continue;

            foreach (var entityNode in entitiesSeq)
            {
                if (entityNode is not MappingDataNode entMap)
                    continue;

                if (!entMap.TryGet("components", out SequenceDataNode? comps) || comps == null)
                    continue;

                // Triad: descending, because the required-reference case removes the component itself.
                for (var compIdx = comps.Count - 1; compIdx >= 0; compIdx--)
                {
                    if (comps[compIdx] is not MappingDataNode compMap)
                        continue;

                    if (!compMap.TryGet("type", out ValueDataNode? typeNode) || typeNode == null)
                        continue;

                    var componentType = typeNode.Value;

                    if (componentType == "ContainerContainer")
                    {
                        if (!compMap.TryGet("containers", out MappingDataNode? containersMap) || containersMap == null)
                            continue;

                        foreach (var (_, containerNode) in containersMap)
                        {
                            if (containerNode is not MappingDataNode containerMap)
                                continue;

                            if (containerMap.TryGet("ents", out SequenceDataNode? entsNode) && entsNode != null)
                            {
                                for (var idx = entsNode.Count - 1; idx >= 0; idx--)
                                {
                                    if (entsNode[idx] is not ValueDataNode entValue || entValue.IsNull)
                                        continue;

                                    if (IsDangling(entValue.Value))
                                    {
                                        entsNode.RemoveAt(idx);
                                        scrubbed++;
                                    }
                                }
                            }

                            if (containerMap.TryGet("ent", out ValueDataNode? entNode) && entNode != null && !entNode.IsNull)
                            {
                                if (IsDangling(entNode.Value))
                                {
                                    containerMap["ent"] = ValueDataNode.Null();
                                    scrubbed++;
                                }
                            }
                        }

                        continue;
                    }

                    if (componentType == "Storage" && compMap.TryGet("storedItems", out MappingDataNode? storedItemsMap) && storedItemsMap != null)
                    {
                        var removeKeys = new List<string>();
                        foreach (var (itemUid, _) in storedItemsMap)
                        {
                            if (IsDangling(itemUid))
                                removeKeys.Add(itemUid);
                        }

                        foreach (var key in removeKeys)
                        {
                            storedItemsMap.Remove(key);
                            scrubbed++;
                        }

                        continue;
                    }

                    // Triad: the reference shapes described above the field tables.
                    if (UidRequiredFieldsDropComponent.TryGetValue(componentType, out var requiredField)
                        && compMap.TryGet(requiredField, out ValueDataNode? requiredNode)
                        && requiredNode != null
                        && !requiredNode.IsNull
                        && IsDangling(requiredNode.Value))
                    {
                        comps.RemoveAt(compIdx);
                        scrubbed++;
                        continue;
                    }

                    if (UidSetFields.TryGetValue(componentType, out var setField))
                        scrubbed += PruneUidSequence(compMap, setField, IsDangling);

                    if (UidSetFieldsSecondary.TryGetValue(componentType, out var setField2))
                        scrubbed += PruneUidSequence(compMap, setField2, IsDangling);

                    if (UidSlotFields.TryGetValue(componentType, out var slotField)
                        && compMap.TryGet(slotField, out SequenceDataNode? slotSeq)
                        && slotSeq != null)
                    {
                        for (var idx = 0; idx < slotSeq.Count; idx++)
                        {
                            if (slotSeq[idx] is ValueDataNode entry && !entry.IsNull && IsDangling(entry.Value))
                            {
                                slotSeq[idx] = ValueDataNode.Null();
                                scrubbed++;
                            }
                        }
                    }

                    if (!UidScalarFields.TryGetValue(componentType, out var scalarFields))
                        continue;

                    foreach (var scalarField in scalarFields)
                    {
                        if (compMap.TryGet(scalarField, out ValueDataNode? scalarNode)
                            && scalarNode != null
                            && !scalarNode.IsNull
                            && IsDangling(scalarNode.Value))
                        {
                            compMap[scalarField] = ValueDataNode.Null();
                            scrubbed++;
                        }
                    }
                }
            }
        }

        return scrubbed;
    }

    private static bool ResetStationBinding(MappingDataNode component)
    {
        var changed = !component.TryGet("boundStation", out ValueDataNode? station) || !station.IsNull
            || !component.TryGet("enabled", out ValueDataNode? enabled) || enabled.Value != "false";
        component["boundStation"] = ValueDataNode.Null();
        component["enabled"] = new ValueDataNode("false");
        return changed;
    }

    internal static void ApplyPaintStyleToAppearance(MappingDataNode appearanceComp, string stylePrototype)
    {
        MappingDataNode appearanceDataInit;
        if (appearanceComp.TryGet("appearanceDataInit", out MappingDataNode? existing) && existing != null)
        {
            appearanceDataInit = existing;
        }
        else
        {
            appearanceDataInit = new MappingDataNode();
            appearanceComp["appearanceDataInit"] = appearanceDataInit;
        }

        appearanceDataInit["enum.PaintableVisuals.Prototype"] = new ValueDataNode(stylePrototype) { Tag = "!type:String" };
    }
}
