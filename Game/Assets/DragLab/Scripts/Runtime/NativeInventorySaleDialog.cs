using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuShell
    {
        VisualElement inventorySaleContent, inventorySaleReview;
        Label inventorySalePayout, inventorySaleSummary, inventorySaleError, inventorySaleNotes;
        Button inventorySaleConfirm;
        InventorySaleQuote inventorySaleQuote;
        PlayerProfile inventorySaleOwner;
        string inventorySaleAssetId, inventorySaleEngineId, inventorySaleBuyerId;
        ValuationKind inventorySaleKind;
        readonly HashSet<string> inventorySaleRetained = new HashSet<string>(StringComparer.Ordinal);
        readonly List<SwitchSurface> inventorySaleSwitches = new List<SwitchSurface>();
        readonly List<RacingSurface> inventorySaleSurfaces = new List<RacingSurface>();
        void InventorySaleSurface(VisualElement element, RacingSurface.Kind kind)
        {
            AddSurface(element, kind);
            inventorySaleSurfaces.Add(element.Q<RacingSurface>());
        }

        void OpenInventorySale(ValuationKind kind, string assetId, string engineId = null)
        {
            if (ModalOpen || game.NativeInventoryMoveBlocksMutation || string.IsNullOrEmpty(assetId)) return;
            inventorySaleKind = kind;
            inventorySaleAssetId = assetId;
            inventorySaleEngineId = engineId;
            inventorySaleOwner = game.Profile;
            inventorySaleBuyerId = game.PricingPolicy?.buyers?.FirstOrDefault()?.id;
            inventorySaleRetained.Clear();
            OpenDialog(kind == ValuationKind.Engine ? "Sell engine" : "Sell inventory item", null,
                new[] { new DialogAction("Cancel", CloseDialog), new DialogAction("Confirm sale", ConfirmInventorySale, true, "dialogSellitem") },
                dismiss: ClearInventorySaleDialog,
                populate: content =>
                {
                    inventorySaleContent = content;
                    var identity = new Label { name = "inventorySaleIdentity", enableRichText = false };
                    content.Add(identity);
                    content.Add(new Label("Buyer") { enableRichText = false });
                    var buyerChoices = new VisualElement { name = "inventorySaleBuyers" };
                    buyerChoices.AddToClassList("choice-group");
                    buyerChoices.style.flexDirection = FlexDirection.Row;
                    content.Add(buyerChoices);
                    var buyers = game.PricingPolicy?.buyers ?? new List<BuyerPolicy>();
                    for (int i = 0; i < buyers.Count; i++)
                    {
                        var buyer = buyers[i];
                        string buyerId = buyer.id;
                        var choice = new Button(() =>
                        {
                            if (!IsInventorySaleDialogOpen()) return;
                            inventorySaleBuyerId = buyerId;
                            RefreshInventorySaleQuote();
                        })
                        {
                            name = "inventorySaleBuyer:" + buyerId,
                            text = buyer.name,
                            focusable = false,
                            tabIndex = -1
                        };
                        choice.AddToClassList("choice-button");
                        choice.AddToClassList(i == 0 ? "choice-first" : i == buyers.Count - 1 ? "choice-last" : "choice-middle");
                        buyerChoices.Add(choice);
                        InventorySaleSurface(choice, i == 0 ? RacingSurface.Kind.ChoiceFirst
                            : i == buyers.Count - 1 ? RacingSurface.Kind.ChoiceLast : RacingSurface.Kind.ChoiceMiddle);
                    }

                    var refresh = new Button(RefreshInventorySaleQuote)
                    {
                        name = "inventorySaleRefresh",
                        text = "Refresh quote",
                        focusable = false,
                        tabIndex = -1
                    };
                    refresh.AddToClassList("action-button");
                    content.Add(refresh);
                    InventorySaleSurface(refresh, RacingSurface.Kind.SecondaryAction);
                    if (kind == ValuationKind.Engine)
                        BuildInventorySaleRetention(content, engineId);
                    inventorySaleNotes = new Label { name = "inventorySaleNotes", enableRichText = false };
                    inventorySaleNotes.AddToClassList("car-warning");
                    content.Add(inventorySaleNotes);
                });
            if (!IsInventorySaleDialogOpen()) return;
            inventorySaleReview = new VisualElement { name = "inventorySaleReview" };
            inventorySaleReview.AddToClassList("part-purchase-review");
            inventorySaleSummary = new Label { name = "inventorySaleSummary", enableRichText = false };
            inventorySalePayout = new Label { name = "inventorySalePayout", enableRichText = false };
            inventorySaleError = new Label { name = "inventorySaleError", enableRichText = false };
            inventorySaleError.AddToClassList("car-critical");
            inventorySaleReview.Add(inventorySaleSummary);
            inventorySaleReview.Add(inventorySalePayout);
            inventorySaleReview.Add(inventorySaleError);
            var actions = root.Q("modalActions");
            actions.parent.Insert(actions.parent.IndexOf(actions), inventorySaleReview);
            inventorySaleConfirm = root.Q<Button>("dialogSellitem");
            root.Q<Label>("inventorySaleIdentity").text = InventorySaleIdentity();
            RefreshInventorySaleQuote();
            ExcludeTabTraversal();
        }

        void BuildInventorySaleRetention(VisualElement content, string engineId)
        {
            var engine = game.Profile.engines.FirstOrDefault(item => item.instanceId == engineId);
            if (engine == null) return;
            content.Add(new Label("Retain selected components in storage") { enableRichText = false });
            content.Add(new Label("Unselected components are sold with the engine. Retained components keep their current condition.")
                { enableRichText = false });
            foreach (var part in EngineWorkshop.Parts(game.Profile, engine))
            {
                string id = part.instanceId;
                var definition = game.Profile.catalog.Find(part.definitionId);
                var row = new VisualElement { name = "inventorySalePart:" + id };
                row.AddToClassList("setting-row");
                content.Add(row);
                var caption = new Label(definition.name) { enableRichText = false };
                caption.AddToClassList("car-fact-label");
                caption.style.flexGrow = 1;
                caption.style.flexShrink = 1;
                row.Add(caption);
                var health = new Label(part.condition.health.ToString("P0") + (part.condition.failed ? " · Failed" : ""))
                    { enableRichText = false };
                health.AddToClassList("car-fact-value");
                health.AddToClassList(part.condition.failed ? "car-critical" : ServiceConditionClass(part.condition.health));
                health.style.flexShrink = 0;
                health.style.marginLeft = 8;
                health.style.marginRight = 8;
                row.Add(health);
                var keep = new Toggle
                {
                    name = "inventorySaleRetain:" + id,
                    value = false,
                    tooltip = "Keep this component and its condition",
                    focusable = false,
                    tabIndex = -1
                };
                keep.AddToClassList("setting-toggle");
                row.Add(keep);
                var surface = new SwitchSurface(keep);
                keep.Q(className: "unity-toggle__input").Add(surface);
                switchSurfaces.Add(surface);
                inventorySaleSwitches.Add(surface);
                surface.SetValue(false);
                keep.RegisterValueChangedCallback(e =>
                {
                    if (!IsInventorySaleDialogOpen()) return;
                    if (e.newValue) inventorySaleRetained.Add(id);
                    else inventorySaleRetained.Remove(id);
                    surface.SetValue(e.newValue);
                    RefreshInventorySaleQuote();
                });
            }
        }

        string InventorySaleIdentity()
        {
            if (inventorySaleKind == ValuationKind.Engine)
            {
                var engine = game.Profile.engines.FirstOrDefault(item => item.instanceId == inventorySaleEngineId);
                if (engine == null) return "Engine unavailable. Refresh the inventory.";
                string location = string.IsNullOrEmpty(engine.parentVehicleId)
                    ? InventoryLocation(SharedInventory.StorageOf(engine.storageId))
                    : InventoryLocation(engine.parentVehicleId);
                return AssemblyOperations.DisplayName(game.Profile, engine) + " · " + location +
                    (string.IsNullOrEmpty(engine.parentVehicleId) ? "" : " · Sale detaches it from the car");
            }
            if (inventorySaleKind == ValuationKind.LooseElement)
            {
                var unit = game.Profile.looseEngineElements.FirstOrDefault(item => item.element?.id == inventorySaleAssetId);
                return unit == null ? "Individual component unavailable. Refresh the inventory." :
                    game.Profile.catalog.Find(unit.definitionId).name + " · Individual unit · " +
                    InventoryLocation(SharedInventory.StorageOf(unit.storageId));
            }
            var part = game.Profile.parts.FirstOrDefault(item => item.instanceId == inventorySaleAssetId);
            return part == null ? "Part unavailable. Refresh the inventory." :
                game.Profile.catalog.Find(part.definitionId).name + " · " + InventoryLocation(SharedInventory.StorageOf(part.storageId));
        }

        void RefreshInventorySaleQuote()
        {
            if (!IsInventorySaleDialogOpen()) return;
            if (game.PricingPolicy?.buyers == null || game.PricingPolicy.buyers.Count == 0)
            {
                inventorySaleQuote = null;
                inventorySalePayout.text = "Receive —";
                inventorySaleError.text = "No buyers are configured. This inventory cannot be sold.";
                inventorySaleConfirm.SetEnabled(false);
                return;
            }
            inventorySaleError.text = "";
            inventorySaleNotes.text = "";
            foreach (var choice in root.Q<VisualElement>("inventorySaleBuyers").Children().OfType<Button>())
                choice.EnableInClassList("selected", choice.name == "inventorySaleBuyer:" + inventorySaleBuyerId);
            try
            {
                if (inventorySaleQuote != null)
                    game.EndNativeInventorySaleReview(inventorySaleQuote);
                inventorySaleQuote = null;
                inventorySaleQuote = game.CaptureNativeInventorySaleQuote(
                    inventorySaleKind, inventorySaleAssetId, inventorySaleBuyerId,
                    inventorySaleKind == ValuationKind.Engine ? inventorySaleRetained : null);
                var quote = inventorySaleQuote;
                inventorySaleSummary.text = quote.BuyerName +
                    (quote.RetainedIds.Count == 0 ? "" : " · " + quote.RetainedIds.Count + " retained");
                inventorySalePayout.text = "Receive " + DisplayUnits.Money(quote.Total) +
                    " · Balance after " + DisplayUnits.Money((long)game.Profile.cash + quote.Total);
                inventorySaleNotes.text = string.Join("\n", quote.Warnings);
                if (quote.Reserved)
                    inventorySaleError.text = "This asset is reserved. See the quote notes for details.";
                inventorySaleConfirm.SetEnabled(!quote.Reserved && !game.NativeInventoryMoveBlocksMutation);
            }
            catch (Exception error)
            {
                inventorySaleQuote = null;
                inventorySaleSummary.text = "";
                inventorySalePayout.text = "Receive —";
                inventorySaleError.text = error.Message;
                inventorySaleConfirm.SetEnabled(false);
            }
        }

        void ConfirmInventorySale()
        {
            if (!IsInventorySaleDialogOpen()) return;
            if (game.NativeInventoryMoveBlocksMutation)
            {
                game.ResolveNativeInventoryMove();
                return;
            }
            if (inventorySaleQuote == null || !ReferenceEquals(game.Profile, inventorySaleOwner))
            {
                inventorySaleError.text = "Inventory changed. Reopen the sale quote.";
                return;
            }
            try
            {
                inventorySaleError.text = "";
                if (!game.BeginNativeInventorySale(inventorySaleQuote))
                {
                    inventorySaleError.text = game.NativeNotice;
                    return;
                }
                WatchInventorySaveDialog(inventorySaleError, "dialogSellitem", "Confirm sale", held =>
                {
                    root.Q<VisualElement>("inventorySaleBuyers")?.SetEnabled(!held);
                    root.Q<Button>("inventorySaleRefresh")?.SetEnabled(!held);
                    inventorySaleContent?.Query<Toggle>().ForEach(toggle => toggle.SetEnabled(!held));
                }, dialogOwner: root.Q<Label>("inventorySaleIdentity"));
            }
            catch (Exception error) { inventorySaleError.text = error.Message; }
        }

        bool IsInventorySaleDialogOpen() => inventorySaleContent != null &&
            root.Q<Label>("inventorySaleIdentity") != null && ModalOpen;

        void ClearInventorySaleDialog()
        {
            game.EndNativeInventorySaleReview(inventorySaleQuote);
            foreach (var surface in inventorySaleSurfaces) surfaces.Remove(surface);
            inventorySaleSurfaces.Clear();
            foreach (var surface in inventorySaleSwitches) switchSurfaces.Remove(surface);
            inventorySaleSwitches.Clear();
            inventorySaleReview?.RemoveFromHierarchy();
            inventorySaleReview = null;
            inventorySaleNotes = null;
            inventorySaleContent = null;
            inventorySaleConfirm = null;
            inventorySaleQuote = null;
            inventorySaleOwner = null;
        }
    }
}
