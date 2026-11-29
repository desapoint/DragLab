using System;
using System.Diagnostics;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
    internal enum NativePartBrowserBuildState
    {
        Capturing, Binding, SettingUp, PricingPlan, ProjectingPlan, ConstructingModel,
        ValidatingSetup, Preparing, Publishing, Complete, Failed, Cancelled
    }

    // Bounded Parts preparation. All mutable model entries remain private until
    // the final same-turn typed read-set fence succeeds.
    internal sealed class NativePartBrowserBuild
    {
        readonly NativePartsBaseReadInputs initialInputs;
        readonly NativePartPreviewCache cache;
        readonly NativePartsBaseReadSet.CaptureSession capture;
        readonly bool deferInventoryPrices;
        NativePartsBaseReadSet readSet;
        NativePartPreviewCache.TypedBinding cacheBinding;
        NativePartBrowser privateModel;
        OrderedCartQueryProjection.BrowserPreviewReference privatePreview;
        CartQueryInput previewCart;
        NativePartBrowserBuildState state=NativePartBrowserBuildState.Capturing;
        internal NativePartBrowserBuildState State=>state;
        internal bool NeedsFreshDisplayPrices=>deferInventoryPrices?state==NativePartBrowserBuildState.Publishing:
            state!=NativePartBrowserBuildState.PricingPlan&&state!=NativePartBrowserBuildState.ProjectingPlan&&
            state!=NativePartBrowserBuildState.ConstructingModel;
        internal bool Complete=>state==NativePartBrowserBuildState.Complete;
        internal bool Failed=>state==NativePartBrowserBuildState.Failed||state==NativePartBrowserBuildState.Cancelled;
        internal bool InputsChanged{get;private set;}
        internal string FailureReason{get;private set;}
        internal int ItemsPrepared{get;private set;}
        internal int PreparationItems{get;private set;}
        internal int CaptureItems=>capture.ItemsCaptured;
        internal int CaptureTotal=>capture.TotalItems;
        internal double CaptureMilliseconds=>capture.CaptureMilliseconds;
        internal double LargestCaptureStepMilliseconds=>capture.LargestCaptureStepMilliseconds;
        internal double ValidationMilliseconds{get;private set;}
        internal double LargestValidationMilliseconds{get;private set;}
        internal double PreparationMilliseconds{get;private set;}
        internal double LargestPreparationStepMilliseconds{get;private set;}
        internal double ModelSetupMilliseconds{get;private set;}
        internal double PublishValidationMilliseconds{get;private set;}
        internal NativePartBrowser Model=>Complete?privateModel:null;
        internal NativePartsBaseReadSet CompletedReadSet=>Complete?readSet:null;
        internal NativePartPreviewCache.TypedBinding CacheBinding=>Complete?cacheBinding:null;

        NativePartBrowserBuild(NativePartsBaseReadInputs inputs,NativePartPreviewCache previewCache)
        {
            initialInputs=inputs;cache=previewCache;capture=NativePartsBaseReadSet.BeginCapture(inputs);
            deferInventoryPrices=inputs.Page=="Inventory"&&inputs.Lines.Length==0;
        }

        internal static NativePartBrowserBuild Begin(NativePartsBaseReadInputs inputs,NativePartPreviewCache cache=null)
        {
            if(inputs==null)throw new ArgumentNullException(nameof(inputs));
            NativePartsOwnerContext.AssertMainThread();
            if(inputs.HasInvalidPriceFacts)throw new ArgumentException("Price facts must have unique nonempty source/asset keys.",nameof(inputs));
            return new NativePartBrowserBuild(inputs,cache);
        }

        // Partial capture uses the initial price facts and independently guards
        // owner and source shape. No outputs escape the private builder.
        internal bool AdvanceCapture(int itemCap,double softMilliseconds)
        {
            NativePartsOwnerContext.AssertMainThread();
            if (state != NativePartBrowserBuildState.Capturing) return false;
            try
            {
                bool captured = capture.Complete || capture.Advance(itemCap,softMilliseconds);
                if (capture.Failed) { Fail(capture.FailureReason,true); return false; }
                if (!captured) return false;
                if (capture.PriceFactsComplete) return true;
                Fail(capture.PriceFactsFailure);
                return false;
            }
            catch (NativePartsStaleInputsException error) { Fail(error.Message,true); return false; }
            catch (Exception error) { Fail(error.Message); return false; }
        }

        internal bool Advance(NativePartsBaseReadInputs freshInputs,int itemCap,double softMilliseconds)
        {
            NativePartsOwnerContext.AssertMainThread();
            if(state==NativePartBrowserBuildState.Complete||Failed)return Complete;
            if(freshInputs==null){Fail("Fresh typed input facts were not supplied.");return false;}
            if(freshInputs.HasInvalidPriceFacts){Fail("Fresh external price facts have duplicate or invalid source/asset keys.");return false;}
            string reason;
            try
            {
            if(state==NativePartBrowserBuildState.Capturing)
            {
                if (!AdvanceCapture(itemCap,softMilliseconds)) return false;
                long validateStart=Stopwatch.GetTimestamp();bool finished=capture.TryFinish(freshInputs,out readSet,out reason,NeedsFreshDisplayPrices);
                if(!finished){Fail(reason,true);return false;}
                RecordValidation(validateStart,true);
                state=NativePartBrowserBuildState.Binding;
                return false;
            }
            if(state==NativePartBrowserBuildState.Binding)
            {
                long bindStart=Stopwatch.GetTimestamp();
                if(cache!=null){try{cacheBinding=cache.BindTyped(readSet,freshInputs,NeedsFreshDisplayPrices);}catch(NativePartsStaleInputsException){RecordValidation(bindStart);throw;}}
                else if(!readSet.MatchesCurrent(freshInputs,out var bindReason,NeedsFreshDisplayPrices)){RecordValidation(bindStart);Fail(bindReason,true);return false;}
                RecordValidation(bindStart);
                state=NativePartBrowserBuildState.SettingUp;
                return false;
            }
            if(state==NativePartBrowserBuildState.SettingUp||state==NativePartBrowserBuildState.PricingPlan||
                state==NativePartBrowserBuildState.ProjectingPlan||state==NativePartBrowserBuildState.ConstructingModel)
            {
                // Recheck source facts for each private step. Empty-cart Inventory
                // checks the initially captured display prices again at publication.
                long setupFenceStart=Stopwatch.GetTimestamp();
                bool setupCurrent=readSet.MatchesCurrent(freshInputs,out reason,NeedsFreshDisplayPrices);
                RecordValidation(setupFenceStart,setupCurrent);
                if(!setupCurrent){Fail(reason,true);return false;}
                AdvanceSetup(freshInputs.Profile);
                return false;
            }
            if(state==NativePartBrowserBuildState.ValidatingSetup)
            {
                long afterSetup=Stopwatch.GetTimestamp();bool stillCurrent=readSet.MatchesCurrent(freshInputs,out reason,NeedsFreshDisplayPrices);RecordValidation(afterSetup,stillCurrent);
                if(!stillCurrent){Fail(reason,true);return false;}
                state=NativePartBrowserBuildState.Preparing;
                return false;
            }
            if(state==NativePartBrowserBuildState.Preparing)
            {
                // The private preparation chunk does not yield or dispatch callbacks.
                long validateStart=Stopwatch.GetTimestamp();bool current=readSet.MatchesCurrent(freshInputs,out reason,NeedsFreshDisplayPrices);RecordValidation(validateStart,current);
                if(!current){Fail(reason,true);return false;}
                long prepareStart=Stopwatch.GetTimestamp();bool built=privateModel.AdvanceBuild(itemCap,softMilliseconds);double prep=ElapsedMs(prepareStart);
                PreparationMilliseconds+=prep;LargestPreparationStepMilliseconds=Math.Max(LargestPreparationStepMilliseconds,prep);ItemsPrepared=privateModel.Entries.Count;
                PreparationItems+=privateModel.LastAdvanceItems;
                if(privateModel.PreparationUnavailable){Fail("Ready Shop product groups are not available; bounded catalog warmup is required.");return false;}
                if(!built)return false;
                state=NativePartBrowserBuildState.Publishing;
                return false;
            }
            if(state==NativePartBrowserBuildState.Publishing)
            {
                long publishStart=Stopwatch.GetTimestamp();bool publishCurrent=readSet.MatchesCurrent(freshInputs,out reason);PublishValidationMilliseconds=ElapsedMs(publishStart);RecordValidation(publishStart,publishCurrent);
                if(!publishCurrent){Fail(reason,true);return false;}
                state=NativePartBrowserBuildState.Complete;
            }
            return Complete;
            }
            catch(NativePartsStaleInputsException error){Fail(error.Message,true);return false;}
            catch(Exception error){Fail(error.Message);return false;}
        }

        void AdvanceSetup(PlayerProfile owner)
        {
            long started=Stopwatch.GetTimestamp();
            switch(state)
            {
                case NativePartBrowserBuildState.SettingUp:
                    previewCart=CartQueryInput.Capture(initialInputs.Lines);
                    // Shop captures the complete stock and dealer facts. Carts
                    // with sales have broader valuation dependencies, so keep
                    // their quote and projection in the same owner turn.
                    if(!CanStagePurchases(previewCart))
                    {
                        privatePreview=OrderedCartQueryProjection.PrepareBrowserPreview(owner,previewCart,
                            PrototypeGame.CartReservationsForQuery(owner),PrototypeGame.CartQueryClock(),initialInputs.Planned);
                        ConstructModel(owner);
                        break;
                    }
                    using(FramePacingProbe.MeasurePartsPhase(FramePacingProbe.PartsPhase.BrowserCurrent))
                        privatePreview=OrderedCartQueryProjection.PrepareBrowserCurrent(owner);
                    if(privatePreview.NoTarget)
                        ConstructModel(owner);
                    else state=NativePartBrowserBuildState.PricingPlan;
                    break;
                case NativePartBrowserBuildState.PricingPlan:
                    string error;
                    using(FramePacingProbe.MeasurePartsPhase(FramePacingProbe.PartsPhase.BrowserPlanTotal))
                        error=OrderedCartQueryProjection.PriceBrowserPlan(owner,privatePreview,previewCart,
                            PrototypeGame.CartReservationsForQuery(owner),PrototypeGame.CartQueryClock());
                    if(error==null)state=NativePartBrowserBuildState.ProjectingPlan;
                    else
                    {
                        privatePreview=privatePreview.WithPlanError(error,initialInputs.Planned);
                        state=NativePartBrowserBuildState.ConstructingModel;
                    }
                    break;
                case NativePartBrowserBuildState.ProjectingPlan:
                    using(FramePacingProbe.MeasurePartsPhase(FramePacingProbe.PartsPhase.BrowserPlanProjection))
                        privatePreview=OrderedCartQueryProjection.PrepareBrowserPlan(owner,privatePreview,previewCart,initialInputs.Planned);
                    state=NativePartBrowserBuildState.ConstructingModel;
                    break;
                default:
                    ConstructModel(owner);
                    break;
            }
            double elapsed=ElapsedMs(started);
            PreparationMilliseconds+=elapsed;
            LargestPreparationStepMilliseconds=Math.Max(LargestPreparationStepMilliseconds,elapsed);
        }

        bool CanStagePurchases(CartQueryInput cart)
        {
            if(initialInputs.Page!="Shop"||cart.Count==0||cart.HasCaptureError)return false;
            for(int i=0;i<cart.Count;i++)
            {
                var line=cart.RowAt(i);
                if(line.IsNull||line.Action!=CartAction.NewSet&&line.Action!=CartAction.NewUnits&&line.Action!=CartAction.BuyUsed)
                    return false;
            }
            return true;
        }

        void ConstructModel(PlayerProfile owner)
        {
            privateModel=new NativePartBrowser(owner,initialInputs.Lines,initialInputs.Planned,initialInputs.Page,
                stock=>Price("Used",stock?.Id),SalePrice,cache,true,true,readSet.ReadyShopGroups,readSet.ReadyShopGroupById,
                cacheBinding,privatePreview);
            privatePreview=null;previewCart=null;
            ModelSetupMilliseconds=privateModel.ConstructorSetupMilliseconds;
            if(privateModel.PreparationUnavailable){Fail("Ready Shop product groups are not available; bounded catalog warmup is required.");return;}
            state=NativePartBrowserBuildState.ValidatingSetup;
        }

        int? Price(string source,string assetKey)
        {
            return initialInputs.TryPrice(source,assetKey,out var fact)?fact.Price:null;
        }
        int SalePrice(string id,bool unit)
        {
            var price=Price(unit?"OwnedUnit":"OwnedPart",id);
            if(!price.HasValue)throw new InvalidOperationException("The current sale valuation is unavailable.");
            return price.Value;
        }
        void RecordValidation(long start,bool ignored)=>RecordValidation(start);
        void RecordValidation(long start)
        {double value=ElapsedMs(start);ValidationMilliseconds+=value;LargestValidationMilliseconds=Math.Max(LargestValidationMilliseconds,value);}
        void Fail(string reason,bool inputsChanged=false){state=NativePartBrowserBuildState.Failed;InputsChanged=inputsChanged;FailureReason=string.IsNullOrEmpty(reason)?"Parts preparation failed.":reason;privateModel?.AbandonBuild();privateModel=null;privatePreview=null;previewCart=null;}
        internal void Cancel(string reason="Parts preparation was cancelled.")
        {if(state==NativePartBrowserBuildState.Complete||Failed)return;state=NativePartBrowserBuildState.Cancelled;FailureReason=reason;privateModel?.AbandonBuild();privateModel=null;privatePreview=null;previewCart=null;}
        static double ElapsedMs(long start)=>(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
    }
}
