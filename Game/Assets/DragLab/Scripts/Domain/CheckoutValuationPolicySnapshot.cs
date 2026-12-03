using System;

namespace DragLab.Domain.Mechanics
{
    // Exact immutable policy values admitted with a checkout quote. The live policy
    // remains the authority; this detached fence detects any subsequent edit.
    internal sealed class CheckoutValuationPolicySnapshot
    {
        readonly string id;
        readonly int version;
        readonly int quoteSeconds;
        readonly long usedPartFraction;
        readonly long scrapFraction;
        readonly long minimumWearFactor;
        readonly long dealerResaleMarkup;
        readonly int dealerHandlingFee;
        readonly long distanceDiscountPerKm;
        readonly long hourDiscount;
        readonly long stressDiscountPerSecond;
        readonly long reconditionDiscount;
        readonly long historyDiscountLimit;
        readonly int defaultBareChassis;
        readonly bool buyersWasNull;
        readonly BuyerRow[] buyers;
        readonly bool modelsWasNull;
        readonly ModelRow[] models;
        readonly bool qualitiesWasNull;
        readonly QualityRow[] qualities;

        CheckoutValuationPolicySnapshot(ValuationPolicy policy)
        {
            id = policy.id;
            version = policy.version;
            quoteSeconds = policy.quoteSeconds;
            usedPartFraction = Bits(policy.usedPartFraction);
            scrapFraction = Bits(policy.scrapFraction);
            minimumWearFactor = Bits(policy.minimumWearFactor);
            dealerResaleMarkup = Bits(policy.dealerResaleMarkup);
            dealerHandlingFee = policy.dealerHandlingFee;
            distanceDiscountPerKm = Bits(policy.distanceDiscountPerKm);
            hourDiscount = Bits(policy.hourDiscount);
            stressDiscountPerSecond = Bits(policy.stressDiscountPerSecond);
            reconditionDiscount = Bits(policy.reconditionDiscount);
            historyDiscountLimit = Bits(policy.historyDiscountLimit);
            defaultBareChassis = policy.defaultBareChassis;

            buyersWasNull = policy.buyers == null;
            buyers = CaptureBuyers(policy.buyers);
            modelsWasNull = policy.models == null;
            models = CaptureModels(policy.models);
            qualitiesWasNull = policy.qualities == null;
            qualities = CaptureQualities(policy.qualities);
        }

        internal static CheckoutValuationPolicySnapshot Capture(ValuationPolicy policy)
        {
            if (policy == null) throw new ArgumentNullException("policy");
            return new CheckoutValuationPolicySnapshot(policy);
        }

        internal bool Matches(ValuationPolicy policy)
        {
            return policy != null && RawEquals(Capture(policy));
        }

        bool RawEquals(CheckoutValuationPolicySnapshot other)
        {
            return other != null &&
                Equal(id, other.id) &&
                version == other.version &&
                quoteSeconds == other.quoteSeconds &&
                usedPartFraction == other.usedPartFraction &&
                scrapFraction == other.scrapFraction &&
                minimumWearFactor == other.minimumWearFactor &&
                dealerResaleMarkup == other.dealerResaleMarkup &&
                dealerHandlingFee == other.dealerHandlingFee &&
                distanceDiscountPerKm == other.distanceDiscountPerKm &&
                hourDiscount == other.hourDiscount &&
                stressDiscountPerSecond == other.stressDiscountPerSecond &&
                reconditionDiscount == other.reconditionDiscount &&
                historyDiscountLimit == other.historyDiscountLimit &&
                defaultBareChassis == other.defaultBareChassis &&
                buyersWasNull == other.buyersWasNull && Equal(buyers, other.buyers) &&
                modelsWasNull == other.modelsWasNull && Equal(models, other.models) &&
                qualitiesWasNull == other.qualitiesWasNull && Equal(qualities, other.qualities);
        }

        static BuyerRow[] CaptureBuyers(System.Collections.Generic.List<BuyerPolicy> source)
        {
            if (source == null) return new BuyerRow[0];
            var rows = new BuyerRow[source.Count];
            for (int i = 0; i < rows.Length; i++)
            {
                var row = source[i];
                rows[i] = row == null ? null : new BuyerRow(row);
            }
            return rows;
        }

        static ModelRow[] CaptureModels(System.Collections.Generic.List<ModelValue> source)
        {
            if (source == null) return new ModelRow[0];
            var rows = new ModelRow[source.Count];
            for (int i = 0; i < rows.Length; i++)
            {
                var row = source[i];
                rows[i] = row == null ? null : new ModelRow(row);
            }
            return rows;
        }

        static QualityRow[] CaptureQualities(System.Collections.Generic.List<QualityValue> source)
        {
            if (source == null) return new QualityRow[0];
            var rows = new QualityRow[source.Count];
            for (int i = 0; i < rows.Length; i++)
            {
                var row = source[i];
                rows[i] = row == null ? null : new QualityRow(row);
            }
            return rows;
        }

        static bool Equal(BuyerRow[] left, BuyerRow[] right)
        {
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (!BuyerRow.Equal(left[i], right[i])) return false;
            return true;
        }

        static bool Equal(ModelRow[] left, ModelRow[] right)
        {
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (!ModelRow.Equal(left[i], right[i])) return false;
            return true;
        }

        static bool Equal(QualityRow[] left, QualityRow[] right)
        {
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (!QualityRow.Equal(left[i], right[i])) return false;
            return true;
        }

        static bool Equal(string left, string right) => string.Equals(left, right, StringComparison.Ordinal);
        static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

        sealed class BuyerRow
        {
            readonly string id;
            readonly string name;
            readonly long parts, engine, chassis, car, incomplete, faulty;

            internal BuyerRow(BuyerPolicy source)
            {
                id = source.id;
                name = source.name;
                parts = Bits(source.parts);
                engine = Bits(source.engine);
                chassis = Bits(source.chassis);
                car = Bits(source.car);
                incomplete = Bits(source.incomplete);
                faulty = Bits(source.faulty);
            }

            internal static bool Equal(BuyerRow left, BuyerRow right)
            {
                if (left == null || right == null) return left == right;
                return CheckoutValuationPolicySnapshot.Equal(left.id, right.id) &&
                    CheckoutValuationPolicySnapshot.Equal(left.name, right.name) &&
                    left.parts == right.parts && left.engine == right.engine &&
                    left.chassis == right.chassis && left.car == right.car &&
                    left.incomplete == right.incomplete && left.faulty == right.faulty;
            }
        }

        sealed class ModelRow
        {
            readonly string model;
            readonly int bareChassis;
            readonly long engineDemand, chassisDemand, carDemand;

            internal ModelRow(ModelValue source)
            {
                model = source.model;
                bareChassis = source.bareChassis;
                engineDemand = Bits(source.engineDemand);
                chassisDemand = Bits(source.chassisDemand);
                carDemand = Bits(source.carDemand);
            }

            internal static bool Equal(ModelRow left, ModelRow right)
            {
                if (left == null || right == null) return left == right;
                return CheckoutValuationPolicySnapshot.Equal(left.model, right.model) &&
                    left.bareChassis == right.bareChassis &&
                    left.engineDemand == right.engineDemand &&
                    left.chassisDemand == right.chassisDemand && left.carDemand == right.carDemand;
            }
        }

        sealed class QualityRow
        {
            readonly string quality;
            readonly long factor;

            internal QualityRow(QualityValue source)
            {
                quality = source.quality;
                factor = Bits(source.factor);
            }

            internal static bool Equal(QualityRow left, QualityRow right)
            {
                if (left == null || right == null) return left == right;
                return CheckoutValuationPolicySnapshot.Equal(left.quality, right.quality) && left.factor == right.factor;
            }
        }
    }
}
