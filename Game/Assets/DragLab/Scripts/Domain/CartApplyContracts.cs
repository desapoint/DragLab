using System;
using System.Collections.Generic;

namespace DragLab.Domain.Mechanics
{
    internal enum CartApplyBranch { SkippedSale, Move, NewSet, NewUnits, BuyUsed }

    internal sealed class CartApplyMalformedSourceException : InvalidOperationException
    {
        internal CartApplyMalformedSourceException(string memberPath)
            : base("Unsupported malformed source: " + memberPath) { }
    }

    internal readonly struct CartApplyIdentityRef : IEquatable<CartApplyIdentityRef>
    {
        internal readonly bool IsVirtual;
        internal readonly string ExistingId;
        internal readonly int TokenOrdinal;

        CartApplyIdentityRef(bool isVirtual, string existingId, int tokenOrdinal)
        { IsVirtual = isVirtual; ExistingId = existingId; TokenOrdinal = tokenOrdinal; }

        internal static CartApplyIdentityRef Existing(string id) => new CartApplyIdentityRef(false, id, -1);
        internal static CartApplyIdentityRef Virtual(int tokenOrdinal) => new CartApplyIdentityRef(true, null, tokenOrdinal);
        public bool Equals(CartApplyIdentityRef other) => IsVirtual == other.IsVirtual && TokenOrdinal == other.TokenOrdinal && ExistingId == other.ExistingId;
        public override bool Equals(object obj) => obj is CartApplyIdentityRef other && Equals(other);
        public override int GetHashCode() => IsVirtual ? unchecked((TokenOrdinal * 397) ^ 1) : ExistingId == null ? 0 : ExistingId.GetHashCode();
        public static bool operator ==(CartApplyIdentityRef left, CartApplyIdentityRef right) => left.Equals(right);
        public static bool operator !=(CartApplyIdentityRef left, CartApplyIdentityRef right) => !left.Equals(right);
    }

    internal sealed class CartApplyIdentity
    {
        internal readonly int TokenOrdinal, RowIndex, QuantityOrdinal;
        internal readonly string MemberPath, Kind;
        internal CartApplyIdentity(int tokenOrdinal, int rowIndex, int quantityOrdinal, string memberPath, string kind)
        { TokenOrdinal = tokenOrdinal; RowIndex = rowIndex; QuantityOrdinal = quantityOrdinal; MemberPath = memberPath; Kind = kind; }
    }

    internal sealed class CartApplyAllocatedIdentity
    {
        internal readonly CartApplyIdentityRef Identity;
        internal readonly string DomainFieldValue;
        internal CartApplyAllocatedIdentity(CartApplyIdentityRef identity, string domainFieldValue)
        { Identity = identity; DomainFieldValue = domainFieldValue; }
    }

    internal interface ICartIdentityAllocator
    {
        CartApplyAllocatedIdentity Allocate(string kind, int rowIndex, int quantityOrdinal, string memberPath);
    }

    internal sealed class CartApplyCatalogProduct
    {
        internal readonly PartDefinition Definition;
        internal readonly bool Found;
        internal readonly int Position, IdentityGroup;
        internal CartApplyCatalogProduct(PartDefinition definition, bool found, int position, int identityGroup)
        { Definition = definition; Found = found; Position = position; IdentityGroup = identityGroup; }
    }

    internal interface ICartCatalogRead : IDisposable
    {
        string[] Models();
        bool FitsModel(string model, PartDefinition definition);
        CartApplyCatalogProduct FindProduct(string id);
        PartDefinition FindDefinition(string id);
        Dictionary<PartCategory, string> Recipe(string model);
        VehicleSpec Spec(string vehicleId);
        BuildResolution Resolve(string vehicleId, IDictionary<PartCategory, string> installed, Tune adjustments = null);
        bool Fits(VehicleSpec spec, PartDefinition definition);
    }

    internal sealed class CartApplyQuote
    {
        internal readonly int Cost, Fee, LocalUnits, ExpressUnits;
        internal CartApplyQuote(int cost, int fee, int localUnits, int expressUnits)
        { Cost = cost; Fee = fee; LocalUnits = localUnits; ExpressUnits = expressUnits; }
    }

    internal sealed class CartApplySupplyDelta
    {
        readonly int[] positions;
        internal readonly int IdentityGroup, Before, After;
        internal readonly bool IsHold;
        internal int[] Positions => (int[])positions.Clone();
        internal CartApplySupplyDelta(int identityGroup, int before, int after, IEnumerable<int> positions, bool isHold)
        {
            IdentityGroup = identityGroup; Before = before; After = after; IsHold = isHold;
            this.positions = positions == null ? Array.Empty<int>() : new List<int>(positions).ToArray();
        }
    }

    internal sealed class CartApplyConsumeReceipt
    {
        readonly CartApplySupplyDelta[] stockDeltas, holdDeltas;
        internal readonly CartApplyQuote Quote;
        internal CartApplySupplyDelta[] StockDeltas => (CartApplySupplyDelta[])stockDeltas.Clone();
        internal CartApplySupplyDelta[] HoldDeltas => (CartApplySupplyDelta[])holdDeltas.Clone();
        internal CartApplyConsumeReceipt(CartApplyQuote quote, IEnumerable<CartApplySupplyDelta> stocks, IEnumerable<CartApplySupplyDelta> holds)
        {
            Quote = quote;
            stockDeltas = stocks == null ? Array.Empty<CartApplySupplyDelta>() : new List<CartApplySupplyDelta>(stocks).ToArray();
            holdDeltas = holds == null ? Array.Empty<CartApplySupplyDelta>() : new List<CartApplySupplyDelta>(holds).ToArray();
        }
    }

    internal interface ICartApplySupply
    {
        CartApplyQuote Quote(PartDefinition definition, int count, bool unit, int quantity = 1);
        CartApplyConsumeReceipt Consume(PartDefinition definition, int count, bool unit);
    }

    internal sealed class CartApplyDealerRead
    {
        internal readonly CartApplyIdentityRef Identity;
        internal readonly bool IsPart, IsUnit, IsOverlayAddition;
        internal readonly string DefinitionId;
        internal readonly int PaidPrice, SourceOrdinal;
        internal CartApplyDealerRead(CartApplyIdentityRef identity, bool isPart, bool isUnit, string definitionId, int paidPrice, int sourceOrdinal, bool isOverlayAddition)
        { Identity = identity; IsPart = isPart; IsUnit = isUnit; DefinitionId = definitionId; PaidPrice = paidPrice; SourceOrdinal = sourceOrdinal; IsOverlayAddition = isOverlayAddition; }
    }

    internal interface ICartApplyState : IDisposable
    {
        bool HasUnsettledRun { get; }
        bool HasCashRead { get; }
        int Cash { get; set; }
        int Reputation { get; }
        PartMoveMemberPolicy MemberPolicy { get; }
        ICartCatalogRead Catalog { get; }
        ICartApplySupply Supply { get; }
        ICartIdentityAllocator Identities { get; }
        int ErrorIndex { get; }
        bool CaptureEffects { get; }
        bool TrackAffectedBuilds { get; }
        IReadOnlyList<CartApplyRowEffect> Effects { get; }
        IEnumerable<PartInstance> PartsInOrder { get; }
        IEnumerable<LooseEngineElement> UnitsInOrder { get; }
        PartMoveCarState FindCarState(string externalCarId);
        IDictionary<PartCategory, string> CarDefinitions(PartMoveCarState car);
        IDictionary<PartCategory, string> EngineDefinitions(PartMoveEngineState engine);
        PartInstance FindPart(CartApplyIdentityRef identity);
        PartInstance FindPartReadOnly(string externalId);
        PartInstance EditPart(PartInstance source);
        LooseEngineElement FindUnit(CartApplyIdentityRef identity);
        LooseEngineElement FindUnitReadOnly(string externalId);
        LooseEngineElement EditUnit(LooseEngineElement source);
        CartApplyDealerRead FindDealerStockReadOnly(string externalAssetId);
        IEnumerable<CartApplyDealerRead> DealerInOrder { get; }
        PartInstance TransferDealerPart(CartApplyDealerRead source);
        LooseEngineElement TransferDealerUnit(CartApplyDealerRead source);
        bool IsCandidateCreated(PartInstance part);
        bool IsCandidateCreated(LooseEngineElement unit);
        void MarkAffectedCar(PartMoveCarState car);
        void MarkChangedPart(PartInstance part);
        void MarkChangedUnit(LooseEngineElement unit);
        CartApplyIdentityRef IdentityFromOwnedField(string id);
        string OwnedFieldValue(CartApplyIdentityRef identity);
        void RemovePart(PartInstance source);
        void AppendPart(PartInstance value);
        void RemoveUnit(LooseEngineElement source);
        void AppendUnit(LooseEngineElement value);
        void RemoveDealerStock(CartApplyDealerRead source);
        void AppendDealerStock(DealerStock value);
        void BeginRow(int rowIndex);
        void CompleteRow(int nextIndex);
        void RecordEffect(CartApplyRowEffect effect);
    }
}

namespace DragLab.Domain.Mechanics
{
    internal enum CartQueryErrorStage
    {
        ApiRequest, TotalSetup, TotalDefaultTime, TotalRow, TotalPostpass,
        FeeSetup, FeeMatch, FeeRow, FeePostpass, PhysicalSetup, PhysicalRow,
        PhysicalResolve, Freshness
    }

    internal enum CartQueryClockReadProvenance { Unread, SuppliedNonzero, CallerProvider }

    // These request nodes contain only owned scalars and arrays. Capturing them
    // neither borrows a profile nor preserves a caller-owned mutable cart row.
    internal sealed class CartQueryLine
    {
        readonly string[] positions;
        internal readonly int RowIndex, Quantity;
        internal readonly bool IsNull, Install, PreparedBlock, PositionsWereNull;
        internal readonly CartAction Action;
        internal readonly string DefinitionId, PreparationOwner, AssetId, Role, DestinationId;
        internal readonly InventoryKind Destination;
        internal string[] Positions => positions == null ? null : (string[])positions.Clone();

        internal CartQueryLine(int rowIndex, PartCartLine row)
        {
            RowIndex = rowIndex;
            IsNull = row == null;
            if (row == null) { PositionsWereNull = true; return; }
            Action = row.action; DefinitionId = row.definitionId; Quantity = row.quantity;
            Install = row.install; PreparedBlock = row.preparedBlock; PreparationOwner = row.preparationOwner;
            AssetId = row.assetId; Role = row.role; DestinationId = row.destinationId; Destination = row.destination;
            PositionsWereNull = row.positions == null;
            positions = row.positions == null ? null : row.positions.ToArray();
        }

        internal PartCartLine ToOwnedLine()
        {
            if (IsNull) return null;
            var result = new PartCartLine
            {
                action = Action, definitionId = DefinitionId, quantity = Quantity, install = Install,
                preparedBlock = PreparedBlock, preparationOwner = PreparationOwner, assetId = AssetId,
                role = Role, destinationId = DestinationId, destination = Destination
            };
            if (positions == null) result.positions = null;
            else result.positions.AddRange(positions);
            return result;
        }
    }

    internal sealed class CartQueryInput
    {
        readonly CartQueryLine[] rows;
        internal readonly bool SourceWasNull;
        internal readonly string CaptureErrorStage, CaptureErrorTypeName, CaptureErrorMessage, CaptureErrorParameterName;
        internal readonly int CaptureErrorIndex;
        internal CartQueryLine[] Rows => (CartQueryLine[])rows.Clone();
        internal int Count => rows.Length;
        internal bool HasCaptureError => CaptureErrorTypeName != null;
        internal CartQueryLine RowAt(int index) => rows[index];

        CartQueryInput(bool sourceWasNull, List<CartQueryLine> rows, string stage, string type,
            string message, string parameter, int errorIndex)
        {
            SourceWasNull = sourceWasNull;
            this.rows = rows.ToArray();
            CaptureErrorStage = stage; CaptureErrorTypeName = type; CaptureErrorMessage = message;
            CaptureErrorParameterName = parameter; CaptureErrorIndex = errorIndex;
        }

        internal static CartQueryInput Capture(IEnumerable<PartCartLine> source)
        {
            var captured = new List<CartQueryLine>();
            if (source == null) return new CartQueryInput(true, captured, null, null, null, null, -1);
            IEnumerator<PartCartLine> iterator = null;
            string stage = "GetEnumerator", errorStage = null, errorType = null, errorMessage = null, errorParameter = null;
            int nextIndex = 0, errorIndex = -1;
            try
            {
                iterator = source.GetEnumerator();
                while (true)
                {
                    stage = "MoveNext";
                    if (!iterator.MoveNext()) break;
                    stage = "Current";
                    var row = iterator.Current;
                    stage = "Row";
                    captured.Add(new CartQueryLine(nextIndex, row));
                    nextIndex++;
                }
            }
            catch (Exception error)
            {
                errorStage = stage; errorType = error.GetType().FullName; errorMessage = error.Message;
                errorParameter = (error as ArgumentException)?.ParamName; errorIndex = nextIndex;
            }
            finally
            {
                try { iterator?.Dispose(); }
                catch (Exception error)
                {
                    // Disposal cannot replace the first observed traversal error.
                    if (errorType == null)
                    {
                        errorStage = "Dispose"; errorType = error.GetType().FullName; errorMessage = error.Message;
                        errorParameter = (error as ArgumentException)?.ParamName; errorIndex = nextIndex;
                    }
                }
            }
            return new CartQueryInput(false, captured, errorStage, errorType, errorMessage, errorParameter, errorIndex);
        }

        internal PartCartLine[] ToOwnedLines()
        {
            var result = new PartCartLine[rows.Length];
            for (int i = 0; i < rows.Length; i++) result[i] = rows[i].ToOwnedLine();
            return result;
        }
    }

    internal sealed class CartQueryOutputRequest
    {
        readonly string[] targetCarIds;
        internal readonly bool IncludeCurrent, IncludeProposed, RunUnassistedProbe;
        internal readonly bool IncludeHealthyCurrent, IncludeHealthyProposed;
        internal readonly bool InferStatCategories;
        internal readonly bool ReuseCurrentForEmptyPlan;
        // Presentation consumers need inspections and stats, not the successful Apply/build graph.
        internal readonly bool PresentationOnly;
        internal readonly InspectionStatRequest Stats;
        internal static readonly CartQueryOutputRequest None = new CartQueryOutputRequest(null, false, false, false);
        internal string[] TargetCarIds => targetCarIds == null ? null : (string[])targetCarIds.Clone();
        internal bool IsCanonicalNone => targetCarIds == null && !IncludeCurrent && !IncludeProposed && !RunUnassistedProbe && !IncludeHealthyCurrent && !IncludeHealthyProposed && Stats == null && !InferStatCategories && !ReuseCurrentForEmptyPlan && !PresentationOnly;

        internal CartQueryOutputRequest(string[] targetCarIds, bool includeCurrent = false,
            bool includeProposed = false, bool runUnassistedProbe = false,
            bool includeHealthyCurrent = false, bool includeHealthyProposed = false,
            InspectionStatRequest stats = null, bool inferStatCategories = false, bool reuseCurrentForEmptyPlan = false,
            bool presentationOnly = false)
        {
            this.targetCarIds = targetCarIds == null ? null : (string[])targetCarIds.Clone();
            IncludeCurrent = includeCurrent; IncludeProposed = includeProposed; RunUnassistedProbe = runUnassistedProbe;
            IncludeHealthyCurrent = includeHealthyCurrent; IncludeHealthyProposed = includeHealthyProposed;
            Stats = stats;
            InferStatCategories = inferStatCategories;
            ReuseCurrentForEmptyPlan = reuseCurrentForEmptyPlan;
            PresentationOnly = presentationOnly;
        }
    }

    // A provider supplies time only: no mutable game-state inspection/mutation,
    // query reentrancy, event pumping or yielding. Use the trusted clock seam.
    internal readonly struct CartQueryClockInput
    {
        internal readonly long RequestedNowTicks;
        internal readonly Func<long> CaptureDefaultNowAtLegacyPoint;
        internal CartQueryClockInput(long requestedNowTicks, Func<long> captureDefaultNowAtLegacyPoint = null)
        { RequestedNowTicks = requestedNowTicks; CaptureDefaultNowAtLegacyPoint = captureDefaultNowAtLegacyPoint; }
    }
}
