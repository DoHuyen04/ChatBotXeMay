using System.Text.RegularExpressions;
using Chatbot.API.Helpers;
using Chatbot.API.Models.Intent;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services.Interfaces;

namespace Chatbot.API.Services
{
    public class ProductRecommendationService : IProductRecommendationService
    {
        private const int HardRejectScore = -10000;

        // Category
        private const int CategoryMatchScore = 32;
        private const int CategoryMismatchPenalty = -10;

        // Price
        private const int PriceExactScore = 38;
        private const int PriceNearScore = 30;
        private const int PriceMediumScore = 22;
        private const int PriceLooseScore = 12;
        private const int PriceFarPenalty = -8;
        private const int PriceVeryFarPenalty = -20;
        private const int PriceTooCheapPenalty = -14;
        private const int PriceWayTooCheapPenalty = -30;
        private const int PriceTooExpensivePenalty = -14;
        private const int PriceWayTooExpensivePenalty = -28;

        // Stock
        private const int InStockScore = 10;
        private const int GoodStockScore = 4;
        private const int HighStockScore = 4;

        // Physical / control
        private const int CompactFitStrongBonus = 18;
        private const int CompactFitBonus = 10;
        private const int CompactMismatchPenalty = -10;
        private const int LowSeatStrongBonus = 18;
        private const int LowSeatBonus = 10;
        private const int LowSeatMismatchPenalty = -12;
        private const int EasyControlBonus = 12;

        // Usage
        private const int StudentBudgetBonus = 14;
        private const int SchoolUsageBonus = 12;
        private const int WorkUsageBonus = 14;
        private const int CityUsageBonus = 10;
        private const int TourUsageBonus = 10;

        // Needs
        private const int FuelSavingBonus = 12;
        private const int LargeStorageBonus = 18;

        // Style
        private const int FemaleStyleBonus = 18;
        private const int MaleStyleBonus = 12;
        private const int FemaleAgainstAggressivePenalty = -12;
        private const int MaleAgainstFemininePenalty = -12;
        private const int SportyBonus = 18;
        private const int ElegantBonus = 16;
        private const int AggressiveBonus = 18;
        private const int CompactStyleBonus = 12;

        // Vehicle type preference
        private const int ScooterForCompactBonus = 8;
        private const int ScooterForFemaleBonus = 12;
        private const int UnderboneForStudentBonus = 5;
        private const int ManualAgainstSoftNeedsPenalty = -12;
        private const int ScooterForWorkBonus = 14;
        private const int ScooterForUrbanCommuteBonus = 10;
        private const int UnderboneAgainstSoftWorkPenalty = -12;
        private const int UnderboneAgainstFemaleUrbanPenalty = -14;
        private const int ManualAgainstWorkPenalty = -18;
        private const int TooCheapMismatchPenalty = -10;
        private const int ContextCoherenceBonus = 8;
        public List<ProductSummaryDto> RankProducts(
            IEnumerable<ProductSummaryDto> products,
            ParsedIntent intent,
            CustomerPreferenceProfile profile,
            string normalizedMessage,
            int take = 5)
        {
            if (products == null)
            {
                return new List<ProductSummaryDto>();
            }
            var filteredProducts = products.ToList();

            var effectiveFilterType = intent.FilterType != PriceFilterType.None
                ? intent.FilterType
                : profile.FilterType;

            var effectivePriceMax = intent.PriceMax ?? profile.PriceMax;
            var effectivePriceMin = intent.PriceMin ?? profile.PriceMin;

            if (effectiveFilterType == PriceFilterType.MaxOnly)
            {
                if (effectivePriceMax.HasValue)
                {
                    filteredProducts = filteredProducts
                        .Where(p => p.Gia <= effectivePriceMax.Value)
                        .ToList();
                }
            }
            else if (effectiveFilterType == PriceFilterType.MinOnly)
            {
                if (effectivePriceMin.HasValue)
                {
                    filteredProducts = filteredProducts
                        .Where(p => p.Gia >= effectivePriceMin.Value)
                        .ToList();
                }
            }
            else if (effectiveFilterType == PriceFilterType.Range ||
                     effectiveFilterType == PriceFilterType.Around)
            {
                if (effectivePriceMax.HasValue)
                {
                    filteredProducts = filteredProducts
                        .Where(p => p.Gia <= effectivePriceMax.Value)
                        .ToList();
                }

                if (effectivePriceMin.HasValue)
                {
                    filteredProducts = filteredProducts
                        .Where(p => p.Gia >= effectivePriceMin.Value)
                        .ToList();
                }
            }
            var excludedBrands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (intent.ExcludedBrands != null)
            {
                foreach (var brand in intent.ExcludedBrands.Where(x => !string.IsNullOrWhiteSpace(x)))
                    excludedBrands.Add(brand.Trim());
            }

            if (profile?.ExcludedBrands != null)
            {
                foreach (var brand in profile.ExcludedBrands.Where(x => !string.IsNullOrWhiteSpace(x)))
                    excludedBrands.Add(brand.Trim());
            }

            if (excludedBrands.Any())
            {
                filteredProducts = filteredProducts
                    .Where(p => !excludedBrands.Any(ex =>
                        string.Equals(p.ThuongHieu, ex, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }
            if (intent.ExcludedCategories != null && intent.ExcludedCategories.Any())
            {
                filteredProducts = filteredProducts
                    .Where(p => !intent.ExcludedCategories.Any(ex =>
                        ContainsAny(p.Loai ?? string.Empty, ex)))
                    .ToList();
            }
            var message = Normalize(normalizedMessage);
            var requestProfile = BuildRequestProfile(intent, profile, message);
            bool removeFuelHungry =
    LooksLikeRemoveFuelHungryRequest(message);

            bool pickBestOnly =
                LooksLikePickBestOnlyRequest(message);

            var previousNames = GetPreviousRecommendedProductNames(profile);

            if ((removeFuelHungry || pickBestOnly) && previousNames.Count > 0)
            {
                var narrowed = filteredProducts
                    .Where(p => !string.IsNullOrWhiteSpace(p.Ten) &&
                                previousNames.Contains(p.Ten.Trim()))
                    .ToList();

                if (narrowed.Count > 0)
                {
                    filteredProducts = narrowed;
                }
            }

            if (removeFuelHungry)
            {
                var fuelEfficient = filteredProducts
                    .Where(IsFuelEfficientProduct)
                    .ToList();
                fuelEfficient = fuelEfficient
    .Where(p => !ContainsAny(p.Ten, "zip"))
    .ToList();
                if (fuelEfficient.Count > 0)
                {
                    filteredProducts = fuelEfficient;
                }

                intent.WantsFuelSaving = true;
                intent.ComparisonFeature ??= "fuel_saving";
            }

            if (pickBestOnly)
            {
                take = 1;

                if (string.IsNullOrWhiteSpace(intent.ComparisonFeature) &&
                    !string.IsNullOrWhiteSpace(profile.LastComparisonFeature))
                {
                    intent.ComparisonFeature = profile.LastComparisonFeature;
                }
            }
            var msg = Normalize(normalizedMessage);

            bool isRelativeCheaperRequest =
                ContainsAny(msg, "re hon", "mem hon", "gia thap hon", "tiet kiem hon");

            bool isRelativeMoreExpensiveRequest =
                ContainsAny(msg, "dat hon", "cao hon", "gia cao hon", "nhinh hon", "nang cap hon");

            if (isRelativeCheaperRequest || isRelativeMoreExpensiveRequest)
            {
                var previousProductsInCandidates = filteredProducts
                    .Where(p => !string.IsNullOrWhiteSpace(p.Ten) &&
                                previousNames.Contains(p.Ten.Trim()))
                    .ToList();

                decimal? anchor = null;

                if (previousProductsInCandidates.Count > 0)
                {
                    anchor = isRelativeCheaperRequest
                        ? previousProductsInCandidates.Min(x => x.Gia)
                        : previousProductsInCandidates.Max(x => x.Gia);
                }

                if (anchor.HasValue)
                {
                    filteredProducts = isRelativeCheaperRequest
                        ? filteredProducts.Where(p => p.Gia < anchor.Value).ToList()
                        : filteredProducts.Where(p => p.Gia > anchor.Value).ToList();
                }
            }
            var rankedCandidates = filteredProducts
                .Select(p =>
                {
                    var context = BuildProductContext(p);
                    var score = CalculateScore(context, intent, requestProfile);

                    return new ScoredCandidate
                    {
                        Product = p,
                        Context = context,
                        Score = score,
                        PriceDistance = GetPriceDistanceForSort(p, intent, profile)
                    };
                })
                .Where(x => x.Score > HardRejectScore)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.PriceDistance)
                .ThenByDescending(x => x.Product.SoLuong)
                .ThenBy(x => x.Product.Gia)
                .ToList();
            Console.WriteLine(
    $"[ProductRecommendationService] RankedCandidates={rankedCandidates.Count}, " +
    $"Take={take}, IsOpenConsultation={requestProfile.IsOpenConsultation}, " +
    $"PreferredBrand={requestProfile.PreferredBrand}, PreferredCategory={requestProfile.PreferredCategory}, " +
    $"ForWork={requestProfile.ForWork}, WantsFuelSaving={requestProfile.WantsFuelSaving}, " +
    $"WantsLargeStorage={requestProfile.WantsLargeStorage}, NeedsLowSeat={requestProfile.NeedsLowSeat}");
            if (rankedCandidates.Count == 0)
            {
                return new List<ProductSummaryDto>();
            }

            var finalTake = take;

            if (!pickBestOnly &&
                (requestProfile.PrefersFemaleStyle ||
                 requestProfile.WantsFuelSaving ||
                 requestProfile.NeedsCompactFit))
            {
                finalTake = Math.Max(finalTake, 3);
            }

            var selected = requestProfile.IsOpenConsultation
                ? SelectDiverseProducts(rankedCandidates, Math.Max(1, finalTake))
                : rankedCandidates.Take(Math.Max(1, finalTake)).ToList();
            Console.WriteLine(
    $"[ProductRecommendationService] SelectedProducts={string.Join(", ", selected.Select(x => x.Product.Ten))}");
            return selected
                .Select(x => x.Product)
                .ToList();
        }

        private static int CalculateScore(ProductContext product, ParsedIntent intent, RequestProfile profile)
        {
            if (ShouldHardReject(product, intent, profile))
            {
                return HardRejectScore;
            }

            var score = 0;

            score += ScoreByCategory(product, profile);
            score += ScoreByPrice(product, intent, profile);
            score += ScoreByStock(product);
            score += ScoreByPhysicalSpecs(product, profile);
            score += ScoreByUsage(product, profile);
            score += ScoreByExtraNeeds(product, profile);
            score += ScoreByStyle(product, profile);
            score += ScoreByBrandPreference(product, profile);
            score += ScoreByVehicleTypeAffinity(product, profile);
            score += ScoreByEngineCc(product, profile);

            var followUpFeatureScore = ScoreByFollowUpFeature(product, intent);

            if (!string.IsNullOrWhiteSpace(intent.ComparisonFeature))
            {
                score += followUpFeatureScore * 2;
            }
            else
            {
                score += followUpFeatureScore;
            }

            score += ScoreByContextCoherence(product, profile);

            return score;
        }
        private static int ScoreByContextCoherence(ProductContext product, RequestProfile profile)
        {
            var score = 0;

            // Nếu cùng lúc hợp đi làm + đi phố + dễ đi thì thưởng thêm
            if (profile.ForWork &&
                (profile.ForCity || profile.WantsEasyControl) &&
                ContainsAny(product.Tags, "di pho", "linh hoat", "de di", "de dieu khien", "thuc dung"))
            {
                score += ContextCoherenceBonus;
            }

            // Nếu nữ + dễ điều khiển + scooter thì thưởng thêm
            if (profile.PrefersFemaleStyle &&
                (profile.WantsEasyControl || profile.NeedsLowSeat || profile.NeedsCompactFit) &&
                product.VehicleType == VehicleType.Scooter)
            {
                score += 8;
            }

            // Nếu đi làm nhưng mẫu quá rẻ và thiên học sinh/xe số thì phạt nhẹ để tránh lọc giá thuần
            if (profile.ForWork &&
                !profile.IsStudent &&
                product.VehicleType == VehicleType.Underbone &&
                product.Price <= 32_000_000m &&
                ContainsAny(product.Tags, "di hoc", "tiet kiem") &&
                !ContainsAny(product.Tags, "cop rong"))
            {
                score += TooCheapMismatchPenalty;
            }

            return score;
        }
        private static int ScoreByFollowUpFeature(ProductContext product, ParsedIntent intent)
        {
            if (string.IsNullOrWhiteSpace(intent.ComparisonFeature))
                return 0;

            return intent.ComparisonFeature switch
            {
                "storage" => ScoreStorageFeature(product),
                "power" => ScorePowerFeature(product),
                "low_seat" => ScoreLowSeatFeature(product),
                "female_fit" => ScoreFemaleFitFeature(product),
                "fuel_saving" => ScoreFuelSavingFeature(product),
                "work_fit" => ScoreWorkFitFeature(product),
                "school_fit" => ScoreSchoolFitFeature(product),
                "ride_comfort" => ScoreRideComfortFeature(product),
                _ => 0
            };
        }

        private static int ScoreStorageFeature(ProductContext product)
        {
            var score = 0;

            if (ContainsAny(product.Tags, "cop rong", "de do", "chua do"))
                score += 30;

            if (ContainsAny(product.Name, "freego", "lead"))
                score += 16;

            if (ContainsAny(product.Name, "latte"))
                score += 10;

            return score;
        }

        private static int ScoreLowSeatFeature(ProductContext product)
        {
            var score = 0;

            if (ContainsAny(product.Tags, "yen thap", "de chong chan"))
                score += 32;

            if (product.SeatHeightMm.HasValue && product.SeatHeightMm.Value <= 770m)
                score += 16;

            if (ContainsAny(product.Name, "zip"))
                score += 12;

            if (ContainsAny(product.Name, "vision", "latte"))
                score += 8;

            return score;
        }

        private static int ScoreFemaleFitFeature(ProductContext product)
        {
            var score = 0;

            if (ContainsAny(product.Tags, "nu tinh", "thanh lich", "nhe nhang", "de di"))
                score += 24;

            if (product.VehicleType == VehicleType.Scooter)
                score += 6;

            if (ContainsAny(product.Name, "latte", "grande", "attila", "venus"))
                score += 18;

            if (ContainsAny(product.Name, "vision", "zip"))
                score += 10;

            if (ContainsAny(product.Tags, "ham ho", "manh me", "dam chac"))
                score -= 16;

            if (ContainsAny(product.Tags, "trung tinh"))
                score += 4;
            if (product.VehicleType == VehicleType.Scooter &&
    ContainsAny(product.Tags, "trung tinh", "de di", "linh hoat"))
            {
                score += 4;
            }
            return score;
        }
        private static int ScorePowerFeature(ProductContext product)
        {
            var score = 0;

            if (ContainsAny(product.Name, "pcx", "air blade", "sh", "vario"))
                score += 30;

            if (ContainsAny(product.Name, "winner", "exciter", "raider", "cbr", "rebel"))
                score += 36;

            if (ContainsAny(product.Name, "vision", "zip", "janus", "latte", "grande", "liberty"))
                score -= 12;

            if (product.EngineCc.HasValue)
            {
                if (product.EngineCc.Value >= 150)
                    score += 16;
                else if (product.EngineCc.Value >= 125)
                    score += 8;
                else
                    score -= 6;
            }

            if (ContainsAny(product.Tags, "manh me", "dam chac", "the thao"))
                score += 10;

            return score;
        }
        private static int ScoreFuelSavingFeature(ProductContext product)
        {
            var score = 0;

            if (ContainsAny(product.Tags, "tiet kiem", "it ton xang"))
                score += 28;

            if (ContainsAny(product.Name, "wave", "future", "sirius", "vision"))
                score += 10;
            if (ContainsAny(product.Name, "air blade", "freego", "address", "lead"))
                score += 6;

            if (ContainsAny(product.Name, "winner", "exciter"))
                score -= 10;
            if (ContainsAny(product.Name, "vision"))
                score += 20;

            if (ContainsAny(product.Name, "freego"))
                score += 14;

            if (ContainsAny(product.Name, "zip"))
                score += 8;
            if (product.VehicleType == VehicleType.Manual)
                score -= 6;

            if (product.EngineCc.HasValue)
            {
                if (product.EngineCc.Value <= 125)
                    score += 6;
                else if (product.EngineCc.Value >= 150)
                    score -= 6;
            }

            return score;
        }

        private static int ScoreWorkFitFeature(ProductContext product)
        {
            var score = 0;

            if (ContainsAny(product.Tags, "di lam", "thuc dung", "trung tinh", "linh hoat", "dam chac"))
                score += 24;

            if (ContainsAny(product.Tags, "nu tinh", "nhe nhang") &&
                !ContainsAny(product.Tags, "trung tinh", "thuc dung"))
            {
                score -= 10;
            }

            if (ContainsAny(product.Name, "zip"))
            {
                score -= 6;
            }

            if (ContainsAny(product.Name, "air blade"))
                score += 18;

            if (ContainsAny(product.Name, "burgman"))
                score += 14;

            if (ContainsAny(product.Name, "freego", "future"))
                score += 10;


            return score;
        }

        private static int ScoreSchoolFitFeature(ProductContext product)
        {
            var score = 0;

            if (ContainsAny(product.Tags, "di hoc", "tiet kiem", "de di", "thuc dung"))
                score += 24;

            if (ContainsAny(product.Name, "vision", "wave", "sirius"))
                score += 10;

            return score;
        }
        private static int ScoreRideComfortFeature(ProductContext product)
        {
            var score = 0;

            if (ContainsAny(product.Tags, "de di", "nhe nhang", "di pho", "linh hoat"))
                score += 18;

            if (ContainsAny(product.Name, "grande", "latte", "vision"))
                score += 12;

            if (ContainsAny(product.Tags, "dam chac"))
                score += 6;

            if (product.VehicleType == VehicleType.Scooter)
                score += 4;

            return score;
        }
        private static bool ShouldHardReject(ProductContext product, ParsedIntent intent, RequestProfile profile)
        {
            if (product.Stock <= 0)
            {
                return true;
            }

            if (profile.DislikesManual && product.VehicleType == VehicleType.Manual)
            {
                return true;
            }

            if (profile.DislikesScooter && product.VehicleType == VehicleType.Scooter)
            {
                return true;
            }

            if (profile.DislikesUnderbone && product.VehicleType == VehicleType.Underbone)
            {
                return true;
            }

            if (profile.WantsScooter && product.VehicleType != VehicleType.Scooter)
            {
                return true;
            }

            if (profile.WantsUnderbone && product.VehicleType != VehicleType.Underbone)
            {
                return true;
            }

            if (profile.WantsManual && product.VehicleType != VehicleType.Manual)
            {
                return true;
            }

            if (intent.FilterType == PriceFilterType.Around && intent.TargetPrice.HasValue)
            {
                var target = intent.TargetPrice.Value;
                var diff = Math.Abs(product.Price - target);

                var maxDiff = profile.NeedsCompactFit || profile.NeedsLowSeat
                    ? 9_000_000m
                    : 8_000_000m;

                if (diff > maxDiff)
                {
                    return true;
                }

                if (!profile.IsStudent && !profile.ForSchool && product.Price < target * 0.72m)
                {
                    return true;
                }
            }

            if (intent.PriceMax.HasValue && product.Price > intent.PriceMax.Value + 5_000_000m)
            {
                return true;
            }

            if (intent.PriceMin.HasValue && product.Price < intent.PriceMin.Value - 5_000_000m)
            {
                return true;
            }

            if ((profile.NeedsCompactFit || profile.NeedsLowSeat) &&
                product.VehicleType == VehicleType.Manual &&
                !profile.RequestedStyles.Contains(StyleTag.Sporty) &&
                !profile.RequestedStyles.Contains(StyleTag.Aggressive))
            {
                return true;
            }
            if (profile.PrefersFemaleStyle &&
    !profile.RequestedStyles.Contains(StyleTag.Sporty) &&
    !profile.RequestedStyles.Contains(StyleTag.Aggressive) &&
    product.VehicleType == VehicleType.Manual)
            {
                return true;
            }
            // Nữ + chưa nói thích xe số thì không nên ưu tiên xe số trong tư vấn mở
            if (profile.PrefersFemaleStyle &&
                product.VehicleType == VehicleType.Underbone &&
                !profile.WantsUnderbone &&
                !profile.IsStudent &&
                !profile.ForSchool)
            {
                return true;
            }
            // Nam + đi làm + không yêu cầu nữ tính/thanh lịch thì loại bớt các mẫu quá thiên nữ
            if (profile.PrefersMaleStyle &&
                profile.ForWork &&
                !profile.RequestedStyles.Contains(StyleTag.Elegant) &&
                ContainsAny(product.Tags, "nu tinh", "nhe nhang", "thanh lich") &&
                !ContainsAny(product.Tags, "trung tinh", "thuc dung", "dam chac"))
            {
                return true;
            }
            if (profile.PrefersMaleStyle &&
    profile.ForWork &&
    !profile.RequestedStyles.Contains(StyleTag.Elegant) &&
    ContainsAny(product.Name, "latte", "grande", "attila", "venus"))
            {
                return true;
            }
            // Soft-refine vẫn phải giữ gần budget hiện tại nếu user đang có mốc giá rõ
            if (!intent.PriceMin.HasValue &&
                !intent.PriceMax.HasValue &&
                !intent.TargetPrice.HasValue &&
                profile.ForWork)
            {
                // Không làm gì riêng ở đây, để tránh hard reject sai khi không có mốc giá thật sự
            }
            return false;
        }
        public string BuildMainReason(ProductSummaryDto product, ParsedIntent intent)
        {
            var feature = ProductHeuristicProfileMapper.Map(product);

            if ((intent.PrefersFemaleStyle || (intent.Target?.Contains("nữ") ?? false)) && feature.FemaleFit)
                return "dáng xe gọn và khá hợp nhu cầu nữ";

            if ((intent.PrefersMaleStyle || (intent.Target?.Contains("nam") ?? false)) && feature.WorkFit)
                return "khá hợp nếu bạn ưu tiên dáng trung tính và đi làm hằng ngày";

            if (intent.WantsFuelSaving && feature.FuelSavingLike)
                return "thiên về tiết kiệm xăng và chi phí sử dụng";

            if ((intent.WantsEasyControl || intent.NeedsLowSeat) && feature.EasyControl)
                return "dễ làm quen và hợp đi hằng ngày";

            if (intent.WantsLargeStorage && feature.LargeStorageLike)
                return "khá tiện nếu bạn hay mang đồ";

            if (intent.ForWork && feature.WorkFit)
                return "khá hợp với nhu cầu đi làm";

            if (intent.ForSchool && feature.SchoolFit)
                return "khá hợp với nhu cầu đi học";

            if (!string.IsNullOrWhiteSpace(intent.Brand) &&
                !intent.ExcludedBrands.Contains(intent.Brand) &&
                string.Equals(product.ThuongHieu, intent.Brand, StringComparison.OrdinalIgnoreCase))
            {
                return $"đúng hãng {intent.Brand} và là một phương án khá gần với mức giá bạn đang cân nhắc";
            }

            if (!string.IsNullOrWhiteSpace(intent.Category) &&
                !string.IsNullOrWhiteSpace(product.Loai) &&
                product.Loai.Contains(intent.Category, StringComparison.OrdinalIgnoreCase))
            {
                return $"đúng nhóm {product.Loai.ToLowerInvariant()} và khá gần với mức giá bạn đang cân nhắc";
            }

            return "là một phương án khá cân bằng trong nhóm đang lọc";
        }
        private static int ScoreByCategory(ProductContext product, RequestProfile profile)
        {
            if (string.IsNullOrWhiteSpace(profile.PreferredCategory))
            {
                return 0;
            }

            var preferred = profile.PreferredCategory.Replace("xe ", "").Trim();

            if (preferred.Contains("ga"))
            {
                return product.VehicleType == VehicleType.Scooter ? CategoryMatchScore : CategoryMismatchPenalty;
            }

            if (preferred.Contains("so"))
            {
                return product.VehicleType == VehicleType.Underbone ? CategoryMatchScore : CategoryMismatchPenalty;
            }

            if (preferred.Contains("con"))
            {
                return product.VehicleType == VehicleType.Manual ? CategoryMatchScore : CategoryMismatchPenalty;
            }

            return 0;
        }

        private static int ScoreByPrice(ProductContext product, ParsedIntent intent, RequestProfile profile)
        {
            var score = 0;
            var price = product.Price;

            if (intent.FilterType == PriceFilterType.Around && intent.TargetPrice.HasValue)
            {
                var target = intent.TargetPrice.Value;
                var diff = Math.Abs(price - target);
                var ratio = target <= 0 ? 0m : price / target;

                if (diff <= 1_000_000m) score += PriceExactScore;
                else if (diff <= 2_000_000m) score += PriceNearScore;
                else if (diff <= 4_000_000m) score += PriceMediumScore;
                else if (diff <= 6_000_000m) score += PriceLooseScore;
                else if (diff <= 8_000_000m) score += PriceFarPenalty;
                else score += PriceVeryFarPenalty;

                if (price < target)
                {
                    if (ratio < 0.75m) score += PriceWayTooCheapPenalty;
                    else if (ratio < 0.85m) score += PriceTooCheapPenalty;
                    else if (ratio < 0.93m) score -= 4;
                    else score += 3;
                }
                else
                {
                    if (ratio <= 1.03m) score += 5;
                    else if (ratio <= 1.08m) score += 1;
                    else if (ratio <= 1.12m) score += PriceTooExpensivePenalty;
                    else score += PriceWayTooExpensivePenalty;
                }

                if ((profile.IsStudent || profile.ForSchool) && price <= target && price <= 40_000_000m)
                {
                    score += 4;
                }

                return score;
            }

            if (intent.PriceMax.HasValue)
            {
                var max = intent.PriceMax.Value;
                var diff = price - max;

                if (price <= max)
                {
                    var below = max - price;
                    score += below <= 2_000_000m ? 18 :
                             below <= 5_000_000m ? 12 :
                             4;
                }
                else
                {
                    score += diff <= 1_000_000m ? -3 :
                             diff <= 3_000_000m ? -10 :
                             -22;
                }
            }

            if (intent.PriceMin.HasValue)
            {
                var min = intent.PriceMin.Value;
                var diff = min - price;

                if (price >= min)
                {
                    var above = price - min;
                    score += above <= 2_000_000m ? 16 :
                             above <= 5_000_000m ? 10 :
                             4;
                }
                else
                {
                    score += diff <= 1_000_000m ? -3 :
                             diff <= 3_000_000m ? -10 :
                             -22;
                }
            }

            if (!intent.PriceMin.HasValue && !intent.PriceMax.HasValue && !intent.TargetPrice.HasValue)
            {
                if (profile.IsStudent)
                {
                    if (price <= 35_000_000m) score += 10;
                    else if (price <= 40_000_000m) score += 6;
                    else if (price <= 45_000_000m) score += 2;
                }
            }

            return score;
        }

        private static int ScoreByStock(ProductContext product)
        {
            var score = 0;

            if (product.Stock > 0) score += InStockScore;
            if (product.Stock >= 3) score += GoodStockScore;
            if (product.Stock >= 7) score += HighStockScore;

            return score;
        }

        private static int ScoreByPhysicalSpecs(ProductContext product, RequestProfile profile)
        {
            var score = 0;

            if (profile.HeightCm.HasValue && product.SeatHeightMm.HasValue)
            {
                var riderHeightMm = profile.HeightCm.Value * 10m;
                var gap = riderHeightMm - product.SeatHeightMm.Value;

                if (gap >= 850m) score += 14;
                else if (gap >= 800m) score += 10;
                else if (gap >= 760m) score += 6;
                else if (gap >= 720m) score += 2;
                else score -= 8;
            }

            if (profile.NeedsCompactFit)
            {
                if (ContainsAny(product.Tags, "nho gon", "gon", "linh hoat"))
                {
                    score += CompactFitStrongBonus;
                }
                else if (product.VehicleType == VehicleType.Scooter)
                {
                    score += CompactFitBonus;
                }

                if (ContainsAny(product.Tags, "dam chac", "to lon", "ham ho"))
                {
                    score += CompactMismatchPenalty;
                }
            }

            if (profile.NeedsLowSeat)
            {
                if (ContainsAny(product.Tags, "yen thap", "de chong chan"))
                {
                    score += LowSeatStrongBonus;
                }
                else if (product.SeatHeightMm.HasValue && product.SeatHeightMm.Value <= 770m)
                {
                    score += LowSeatBonus;
                }
                else if (product.SeatHeightMm.HasValue && product.SeatHeightMm.Value >= 785m)
                {
                    score += LowSeatMismatchPenalty;
                }
            }

            if (profile.WantsEasyControl)
            {
                if (ContainsAny(product.Tags, "de dieu khien", "de di", "linh hoat"))
                {
                    score += EasyControlBonus;
                }
                else if (product.VehicleType == VehicleType.Scooter)
                {
                    score += 6;
                }
            }

            if (profile.HeightCm.HasValue && profile.HeightCm.Value <= 150)
            {
                if (ContainsAny(product.Tags, "yen thap", "de chong chan", "nho gon"))
                {
                    score += 10;
                }
            }

            return score;
        }

        private static int ScoreByUsage(ProductContext product, RequestProfile profile)
        {
            var score = 0;

            if (profile.IsStudent)
            {
                if (product.Price <= 35_000_000m) score += StudentBudgetBonus;
                else if (product.Price <= 40_000_000m) score += 8;
                else if (product.Price <= 45_000_000m) score += 3;

                if (ContainsAny(product.Tags, "di hoc", "tiet kiem", "thuc dung", "de di"))
                {
                    score += 10;
                }

                if (product.VehicleType == VehicleType.Underbone)
                {
                    score += UnderboneForStudentBonus;
                }
                else if (product.VehicleType == VehicleType.Scooter)
                {
                    score += 8;
                }

                if (profile.PrefersFemaleStyle && product.VehicleType == VehicleType.Scooter)
                {
                    score += 8;
                }

            }

            if (profile.ForSchool)
            {
                if (ContainsAny(product.Tags, "di hoc", "tiet kiem", "linh hoat", "thuc dung"))
                {
                    score += SchoolUsageBonus;
                }
            }

            if (profile.ForWork)
            {
                if (ContainsAny(product.Tags, "di pho", "thuc dung", "trung tinh", "linh hoat", "dam chac"))
                {
                    score += WorkUsageBonus;
                }

                if (product.VehicleType == VehicleType.Scooter)
                {
                    score += ScooterForWorkBonus;

                    if (ContainsAny(product.Tags, "trung tinh", "thuc dung", "di lam", "linh hoat"))
                    {
                        score += 10;
                    }
                }
                else if (product.VehicleType == VehicleType.Underbone)
                {
                    score += 2;
                }
                else if (product.VehicleType == VehicleType.Manual)
                {
                    score += ManualAgainstWorkPenalty;
                }

                // nếu đi làm + đi phố / linh hoạt / dễ đi thì xe ga nên nổi hơn
                if (profile.ForCity || profile.WantsEasyControl || profile.WantsLargeStorage)
                {
                    if (product.VehicleType == VehicleType.Scooter)
                    {
                        score += ScooterForUrbanCommuteBonus;
                    }
                    else if (product.VehicleType == VehicleType.Underbone)
                    {
                        score += UnderboneAgainstSoftWorkPenalty;
                    }
                }

                // nam đi làm: giảm xe quá nữ tính
                if (profile.PrefersMaleStyle && ContainsAny(product.Tags, "nu tinh", "nhe nhang"))
                {
                    score -= 22;
                }

                if (profile.PrefersMaleStyle &&
                    ContainsAny(product.Tags, "trung tinh", "dam chac", "di lam", "thuc dung"))
                {
                    score += 12;
                }
                if (profile.PrefersMaleStyle &&
    profile.ForWork &&
    product.VehicleType == VehicleType.Scooter &&
    ContainsAny(product.Name, "air blade", "burgman", "freego", "lead"))
                {
                    score += 10;
                }
                // nữ đi làm: ưu tiên dễ đi, linh hoạt; hạn chế xe số nếu không có tín hiệu xe số rõ ràng
                if (profile.PrefersFemaleStyle && ContainsAny(product.Tags, "ham ho", "manh me", "dam chac"))
                {
                    score -= 12;
                }

                if (profile.PrefersFemaleStyle &&
                    ContainsAny(product.Tags, "de di", "de dieu khien", "linh hoat", "di pho"))
                {
                    score += 8;
                }

                if (profile.PrefersFemaleStyle &&
                    product.VehicleType == VehicleType.Underbone &&
                    !profile.WantsUnderbone &&
                    !profile.IsStudent)
                {
                    score += UnderboneAgainstFemaleUrbanPenalty;
                }
                if (profile.PrefersMaleStyle &&
    product.VehicleType == VehicleType.Scooter &&
    ContainsAny(product.Tags, "trung tinh", "dam chac", "di lam", "thuc dung", "linh hoat"))
                {
                    score += 12;
                }
                if (profile.PrefersMaleStyle &&
    profile.ForWork &&
    product.VehicleType == VehicleType.Scooter &&
    ContainsAny(product.Tags, "nu tinh", "nhe nhang", "thanh lich") &&
    !ContainsAny(product.Tags, "trung tinh", "dam chac", "thuc dung"))
                {
                    score -= 14;
                }
            }

            if (profile.ForCity && ContainsAny(product.Tags, "di pho", "linh hoat", "nho gon", "trung tinh"))
            {
                score += CityUsageBonus;
            }

            if (profile.ForTour && ContainsAny(product.Tags, "di tour", "duong dai", "manh me"))
            {
                score += TourUsageBonus;
            }
            if (profile.ForWork &&
    profile.PrefersMaleStyle &&
    product.VehicleType == VehicleType.Scooter &&
    ContainsAny(product.Tags, "trung tinh", "dam chac", "di lam", "thuc dung", "linh hoat"))
            {
                score += 10;
            }
            if (profile.PrefersMaleStyle &&
    profile.ForWork &&
    ContainsAny(product.Name, "latte", "grande", "attila", "venus"))
            {
                score -= 24;
            }
            return score;
        }

        private static int ScoreByExtraNeeds(ProductContext product, RequestProfile profile)
        {

            var score = 0;

            if (profile.WantsFuelSaving)
            {
                if (ContainsAny(product.Name, "vision"))
                {
                    score += 18;
                }

                if (ContainsAny(product.Name, "freego"))
                {
                    score += 12;
                }

                if (ContainsAny(product.Name, "zip"))
                {
                    score += 8;
                }
                if (ContainsAny(product.Tags, "tiet kiem", "it ton xang"))
                {
                    score += FuelSavingBonus;
                }
                else if (ContainsAny(product.Name, "wave", "future", "sirius", "vision", "jupiter"))
                {
                    score += 10;
                }
                else if (ContainsAny(product.Name, "air blade", "freego", "address", "lead"))
                {
                    score += 5;
                }
                else
                {
                    score -= 6;
                }

                if (product.EngineCc.HasValue)
                {
                    if (product.EngineCc.Value <= 125)
                        score += 4;
                    else if (product.EngineCc.Value >= 150)
                        score -= 4;
                }
            }

            if (profile.WantsLargeStorage)
            {
                if (ContainsAny(product.Tags, "cop rong", "de do", "chua do"))
                {
                    score += LargeStorageBonus;
                }
                else if (ContainsAny(product.Name, "freego", "lead", "latte"))
                {
                    score += 10;
                }
                else
                {
                    score -= 6;
                }
            }

            if (profile.NeedsLowSeat)
            {
                if (ContainsAny(product.Tags, "yen thap", "de chong chan"))
                {
                    score += 12;
                }
                else if (product.SeatHeightMm.HasValue && product.SeatHeightMm.Value <= 770m)
                {
                    score += 8;
                }
                else if (product.SeatHeightMm.HasValue && product.SeatHeightMm.Value >= 785m)
                {
                    score -= 8;
                }
                else
                {
                    score -= 4;
                }
            }

            if (profile.WantsEasyControl)
            {
                if (ContainsAny(product.Tags, "de dieu khien", "de di", "linh hoat"))
                {
                    score += 10;
                }
                else if (product.VehicleType == VehicleType.Scooter)
                {
                    score += 5;
                }
                else
                {
                    score -= 4;
                }
            }

            return score;
        }
        private static int ScoreByStyle(ProductContext product, RequestProfile profile)
        {
            var score = 0;

            if (profile.PrefersFemaleStyle)
            {
                if (ContainsAny(product.Tags, "nu tinh", "thanh lich", "nhe nhang", "trung tinh", "de di"))
                {
                    score += FemaleStyleBonus;
                }

                    if (ContainsAny(product.Tags, "ham ho", "qua to", "dam chac", "manh me"))
                {
                    score += FemaleAgainstAggressivePenalty;
                }


                if (product.VehicleType == VehicleType.Manual &&
                    !profile.RequestedStyles.Contains(StyleTag.Sporty) &&
                    !profile.RequestedStyles.Contains(StyleTag.Aggressive))
                {
                    score -= 14;
                }


                if (ContainsAny(product.Tags, "nam tinh") &&
                    !profile.RequestedStyles.Contains(StyleTag.Sporty))
                {
                    score -= 10;
                }
                if (ContainsAny(product.Tags, "ca tinh", "the thao", "nam tinh", "ham ho", "manh me") &&
    !profile.RequestedStyles.Contains(StyleTag.Sporty) &&
    !profile.RequestedStyles.Contains(StyleTag.Aggressive))
                {
                    score -= 18;
                }
            }

            if (profile.PrefersMaleStyle)
            {
                if (ContainsAny(product.Tags, "nam tinh", "the thao", "trung tinh", "dam chac", "thuc dung"))
                {
                    score += 16;
                }

                // phạt mạnh hơn với xe quá nữ tính
                if (ContainsAny(product.Tags, "nu tinh", "nhe nhang", "thanh lich"))
                {
                    score -= 32;
                }
                if (ContainsAny(product.Name, "attila", "venus") &&
    profile.PrefersMaleStyle &&
    !profile.RequestedStyles.Contains(StyleTag.Elegant))
                {
                    score -= 20;
                }
                // nếu là nam + đi làm thì phạt rất mạnh xe thiên nữ tính
                if (profile.ForWork && ContainsAny(product.Tags, "nu tinh", "nhe nhang", "thanh lich"))
                {
                    score -= 34;
                }
                if (profile.ForWork &&
    ContainsAny(product.Name, "latte", "grande", "attila", "venus"))
                {
                    score -= 26;
                }
                // nam + đi làm thì thưởng thêm xe trung tính / thực dụng / đầm chắc
                if (profile.ForWork && ContainsAny(product.Tags, "trung tinh", "dam chac", "di lam", "thuc dung"))
                {
                    score += 14;
                }

                if (profile.PrefersMaleStyle && profile.ForWork &&
                    product.VehicleType == VehicleType.Scooter &&
                    ContainsAny(product.Tags, "trung tinh", "dam chac", "di lam", "thuc dung"))
                {
                    score += 12;
                }

                // manual không phải lúc nào cũng tốt nếu không có tín hiệu sporty rõ
                if (profile.ForWork &&
                    product.VehicleType == VehicleType.Manual &&
                    !profile.RequestedStyles.Contains(StyleTag.Sporty) &&
                    !profile.RequestedStyles.Contains(StyleTag.Aggressive))
                {
                    score -= 10;
                }

                // underbone đi làm có thể chấp nhận nhưng không nên nổi hơn scooter trung tính
                if (profile.ForWork &&
                    product.VehicleType == VehicleType.Underbone &&
                    !profile.WantsUnderbone)
                {
                    score -= 4;
                }
                // Nam: ưu tiên các mẫu trung tính / thể thao / thực dụng hơn xe số phổ thông
                if (ContainsAny(product.Name, "air blade", "winner", "future", "pcx"))
                {
                    score += 20;
                }

                // Wave vẫn có thể phù hợp vì bền và tiết kiệm,
                // nhưng không nên đứng đầu khi user chỉ nói "cho nam" hoặc "honda đi"
                if (ContainsAny(product.Name, "wave"))
                {
                    score -= 10;
                }
            }
    

            foreach (var style in profile.RequestedStyles)
            {
                if (style == StyleTag.Sporty &&
                    ContainsAny(product.Tags, "the thao", "nang dong", "ca tinh"))
                {
                    score += SportyBonus;
                }

                if (style == StyleTag.Elegant &&
                    ContainsAny(product.Tags, "thanh lich", "nhe nhang", "sang", "nu tinh"))
                {
                    score += ElegantBonus;
                }

                if (style == StyleTag.Aggressive &&
                    ContainsAny(product.Tags, "ham ho", "manh me", "ca tinh", "the thao", "dam chac"))
                {
                    score += AggressiveBonus;
                }

                if (style == StyleTag.Compact &&
                    ContainsAny(product.Tags, "nho gon", "gon", "linh hoat", "de di", "de dieu khien"))
                {
                    score += CompactStyleBonus;
                }
            }

            if (profile.NeedsCompactFit || profile.NeedsLowSeat)
            {
                if (product.VehicleType == VehicleType.Manual &&
                    !profile.RequestedStyles.Contains(StyleTag.Sporty) &&
                    !profile.RequestedStyles.Contains(StyleTag.Aggressive))
                {
                    score += ManualAgainstSoftNeedsPenalty;
                }

                if (ContainsAny(product.Tags, "dam chac", "to lon"))
                {
                    score -= 8;
                }
            }

            if (profile.RequestedStyles.Contains(StyleTag.Sporty) || profile.RequestedStyles.Contains(StyleTag.Aggressive))
            {
                if (ContainsAny(product.Tags, "nu tinh", "nhe nhang", "thanh lich"))
                {
                    if (profile.PrefersMaleStyle)
                    {
                        score -= 18;
                    }
                    else if (!ContainsAny(product.Tags, "trung tinh", "thuc dung"))
                    {
                        score -= 10;
                    }
                }
            }
            if (profile.PrefersMaleStyle && profile.ForWork)
            {
                if (product.VehicleType == VehicleType.Manual &&
                    !profile.RequestedStyles.Contains(StyleTag.Sporty) &&
                    !profile.RequestedStyles.Contains(StyleTag.Aggressive))
                {
                    score -= 6;
                }
            }

            if (profile.PrefersFemaleStyle)
            {
                if (product.VehicleType == VehicleType.Scooter)
                {
                    score += 6;
                }

                if (product.VehicleType == VehicleType.Underbone &&
                    !profile.IsStudent &&
                    !profile.ForSchool)
                {
                    score -= 4;
                }
            }
            if (profile.PrefersFemaleStyle)
            {
                if (ContainsAny(product.Name, "vision", "latte", "grande", "zip", "janus"))
                    score += 18;

                if (ContainsAny(product.Name, "future", "wave") && !profile.WantsUnderbone)
                    score -= 12;

                if (ContainsAny(product.Name, "pcx", "sh", "rebel", "cbr"))
                    score -= 18;

                if (ContainsAny(product.Name, "air blade"))
                    score += 4;
            }
            return score;
        }

        private static int ScoreByBrandPreference(ProductContext product, RequestProfile profile)
        {
            if (string.IsNullOrWhiteSpace(profile.PreferredBrand))
            {
                return 0;
            }

            return string.Equals(product.Brand, profile.PreferredBrand, StringComparison.OrdinalIgnoreCase)
                ? 14
                : 0;
        }

        private static int ScoreByVehicleTypeAffinity(ProductContext product, RequestProfile profile)
        {
            var score = 0;

            if (profile.NeedsCompactFit && product.VehicleType == VehicleType.Scooter)
            {
                score += ScooterForCompactBonus;
            }

            if (profile.PrefersFemaleStyle && product.VehicleType == VehicleType.Scooter)
            {
                score += ScooterForFemaleBonus;
            }

            if (profile.PrefersFemaleStyle &&
                product.VehicleType == VehicleType.Underbone &&
                !profile.WantsUnderbone)
            {
                score -= 18;
            }

            if (profile.PrefersFemaleStyle &&
                product.VehicleType == VehicleType.Scooter &&
                !profile.WantsUnderbone)
            {
                score += 10;
            }

            if ((profile.NeedsCompactFit || profile.NeedsLowSeat) &&
                product.VehicleType == VehicleType.Underbone &&
                !profile.PrefersFemaleStyle)
            {
                score += 4;
            }

            // NEW: đi làm mà không yêu cầu xe số/côn thì nên ưu tiên scooter hơn
            if (profile.ForWork && !profile.WantsUnderbone && !profile.WantsManual)
            {
                if (product.VehicleType == VehicleType.Scooter)
                {
                    score += 10;
                }
                else if (product.VehicleType == VehicleType.Underbone)
                {
                    score -= 8;
                }
                else if (product.VehicleType == VehicleType.Manual)
                {
                    score -= 20;
                }
                if (profile.ForWork &&
    !profile.RequestedStyles.Contains(StyleTag.Sporty) &&
    !profile.RequestedStyles.Contains(StyleTag.Aggressive) &&
    product.VehicleType == VehicleType.Manual &&
    ContainsAny(product.Tags, "the thao", "ham ho", "manh me"))
                {
                    score -= 12;
                }
            }

            // NEW: đi phố / dễ điều khiển / cốp rộng là các tín hiệu mềm nghiêng scooter
            if ((profile.ForCity || profile.WantsEasyControl || profile.WantsLargeStorage) &&
                !profile.WantsUnderbone &&
                !profile.WantsManual)
            {
                if (product.VehicleType == VehicleType.Scooter)
                {
                    score += 8;
                }
                else if (product.VehicleType == VehicleType.Underbone)
                {
                    score -= 6;
                }
            }
            if (profile.PrefersFemaleStyle &&
    string.Equals(product.Brand, "honda", StringComparison.OrdinalIgnoreCase))
            {
                if (ContainsAny(product.Name, "vision"))
                    score += 24;

                if (ContainsAny(product.Name, "air blade"))
                    score += 10;

                if (ContainsAny(product.Name, "future", "wave") && !profile.WantsUnderbone)
                    score -= 18;

                if (ContainsAny(product.Name, "pcx", "sh") && !profile.RequestedStyles.Contains(StyleTag.Elegant))
                    score -= 14;
            }
            return score;
        }
        private static bool ShouldUseOpenConsultationMode(
    ParsedIntent intent,
    CustomerPreferenceProfile conversationProfile,
    string message)
        {
            bool hasBrand =
                !string.IsNullOrWhiteSpace(intent.Brand) ||
                !string.IsNullOrWhiteSpace(conversationProfile.PreferredBrand);

            bool hasCategory =
                !string.IsNullOrWhiteSpace(intent.Category) ||
                !string.IsNullOrWhiteSpace(conversationProfile.PreferredCategory);

            bool hasBudget =
                intent.TargetPrice.HasValue ||
                intent.PriceMin.HasValue ||
                intent.PriceMax.HasValue ||
                conversationProfile.TargetPrice.HasValue ||
                conversationProfile.PriceMin.HasValue ||
                conversationProfile.PriceMax.HasValue;

            bool hasUsageSignal =
                intent.ForWork || intent.ForSchool || intent.ForCity || intent.ForTour ||
                conversationProfile.ForWork || conversationProfile.ForSchool ||
                conversationProfile.ForCity || conversationProfile.ForTour;

            bool hasNeedSignal =
                intent.WantsFuelSaving || intent.WantsLargeStorage || intent.WantsEasyControl || intent.NeedsLowSeat ||
                conversationProfile.WantsFuelSaving || conversationProfile.WantsLargeStorage ||
                conversationProfile.WantsEasyControl || conversationProfile.NeedsLowSeat;

            bool hasTargetSignal =
                !string.IsNullOrWhiteSpace(intent.Target) ||
                !string.IsNullOrWhiteSpace(conversationProfile.Target);

            // Chỉ xem là open consultation khi thật sự còn khá mở
            return !hasBrand &&
                   !hasCategory &&
                   !hasBudget &&
                   !hasUsageSignal &&
                   !hasNeedSignal &&
                   !hasTargetSignal &&
                   !ContainsAny(message,
                       "xe ga", "xe so", "xe con",
                       "honda", "yamaha", "suzuki", "sym", "piaggio",
                       "tiet kiem xang", "cop rong", "de chong chan",
                       "di lam", "di hoc", "di pho");
        }
        private static RequestProfile BuildRequestProfile(
            ParsedIntent intent,
            CustomerPreferenceProfile conversationProfile,
            string message)
        {
            var target = Normalize(intent.Target);
            var preferredCategory = Normalize(intent.Category);
            var preferredBrand = Normalize(intent.Brand);

            if (string.IsNullOrWhiteSpace(preferredCategory) && !string.IsNullOrWhiteSpace(conversationProfile.PreferredCategory))
            {
                preferredCategory = Normalize(conversationProfile.PreferredCategory);
            }

            if (string.IsNullOrWhiteSpace(target) && !string.IsNullOrWhiteSpace(conversationProfile.Target))
            {
                target = Normalize(conversationProfile.Target);
            }
            var excludedBrandSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (intent.ExcludedBrands != null)
            {
                foreach (var brand in intent.ExcludedBrands.Where(x => !string.IsNullOrWhiteSpace(x)))
                    excludedBrandSet.Add(Normalize(brand));
            }

            if (conversationProfile.ExcludedBrands != null)
            {
                foreach (var brand in conversationProfile.ExcludedBrands.Where(x => !string.IsNullOrWhiteSpace(x)))
                    excludedBrandSet.Add(Normalize(brand));
            }

            if (intent.ExcludedBrands != null)
            {
                foreach (var b in intent.ExcludedBrands)
                    excludedBrandSet.Add(Normalize(b));
            }

            if (string.IsNullOrWhiteSpace(preferredBrand) &&
                !string.IsNullOrWhiteSpace(conversationProfile.PreferredBrand) &&
                !excludedBrandSet.Contains(Normalize(conversationProfile.PreferredBrand)))
            {
                preferredBrand = Normalize(conversationProfile.PreferredBrand);
            }

            if (!string.IsNullOrWhiteSpace(preferredBrand) &&
                excludedBrandSet.Contains(preferredBrand))
            {
                preferredBrand = null;
            }

            var dislikesManual =
                conversationProfile.ExcludedCategories.Contains("côn tay") ||
                ContainsAny(message, "khong thich xe con", "khong thich con", "khong muon xe con", "ne xe con", "ghet xe con");

            var dislikesScooter =
                conversationProfile.ExcludedCategories.Contains("xe ga") ||
                ContainsAny(message, "khong thich xe ga", "khong muon xe ga", "ne xe ga", "ghet xe ga");

            var dislikesUnderbone =
                conversationProfile.ExcludedCategories.Contains("xe số") ||
                ContainsAny(message, "khong thich xe so", "khong muon xe so", "ne xe so", "ghet xe so");
            var explicitlyWants50cc =
    ContainsAffirmativeAny(message,
        "50cc", "xe 50", "xe 50cc",
        "chua co bang", "chưa có bằng",
        "hoc sinh", "học sinh",
        "khong can bang", "không cần bằng");
            var explicitlyWantsScooter =
    ContainsAffirmativeAny(message, "muon xe ga", "thich xe ga", "chon xe ga", "tay ga");

            var explicitlyWantsUnderbone =
                ContainsAffirmativeAny(message, "muon xe so", "thich xe so", "chon xe so");

            var explicitlyWantsManual =
                ContainsAffirmativeAny(message, "muon xe con", "chon xe con", "thich xe con", "xe con tay", "muon con tay", "thich con tay", "chon con tay");

            var needsCompactFit =
                ContainsAffirmativeAny(message,
                    "dang nguoi nho", "dang nguoi nho gon", "voc dang nho", "nguoi nho", "nho con",
                    "nho gon", "gon nhe", "xe gon", "dang gon", "than hinh nho",
                    "nguoi be", "nho nhan", "xe dung qua to", "xe khong qua to")
                || conversationProfile.NeedsLowSeat
                || (conversationProfile.HeightCm.HasValue && conversationProfile.HeightCm.Value <= 155);

            var needsLowSeat =
                conversationProfile.NeedsLowSeat
                || ContainsAffirmativeAny(message,
                    "de chong chan", "yen thap", "chan ngan", "nguoi thap", "thap", "de xuong chan",
                    "xe thap", "de cham chan", "yen khong cao", "de dung chan");

            var wantsEasyControl =
    conversationProfile.WantsEasyControl ||
    ContainsAffirmativeAny(message,
        "de di", "de dieu khien", "nhe", "linh hoat", "de xoay tro",
        "de quay dau", "de dat", "de dung", "de lam quen",
        "di pho", "di lai hang ngay");

            var requestedStyles = MergeStyles(conversationProfile.RequestedStyles, ExtractRequestedStyles(message));
            var genderPreference = ResolveGenderPreference(message, target, conversationProfile);
            return new RequestProfile
            {
                RawMessage = message,
                PreferredCategory = string.IsNullOrWhiteSpace(preferredCategory) ? null : preferredCategory,
                PreferredBrand = string.IsNullOrWhiteSpace(preferredBrand) ? null : preferredBrand,

                IsStudent =
                    ContainsAny(target, "sinh vien", "sinhvien") ||
                    ContainsAffirmativeAny(message, "sinh vien", "sinhvien"),

                ForSchool = conversationProfile.ForSchool || ContainsAffirmativeAny(message, "di hoc", "den truong", "hoc hang ngay"),
                ForWork = conversationProfile.ForWork || ContainsAffirmativeAny(message, "di lam", "cong so", "di lam hang ngay"),
                ForCity = conversationProfile.ForCity || ContainsAffirmativeAny(message, "di pho", "trong pho", "do thi", "hang ngay", "di lam hang ngay", "linh hoat", "di lai hang ngay"),
                ForTour = conversationProfile.ForTour || ContainsAffirmativeAny(message, "di tour", "duong dai", "di xa", "phuot"),
                ExplicitlyWants50cc = explicitlyWants50cc,
                WantsEasyControl = wantsEasyControl,
                WantsFuelSaving = conversationProfile.WantsFuelSaving || ContainsAffirmativeAny(message, "tiet kiem xang", "it ton xang"),
                WantsLargeStorage = conversationProfile.WantsLargeStorage || ContainsAffirmativeAny(message, "cop rong", "de do", "chua do"),

                WantsScooter = !dislikesScooter &&
    (explicitlyWantsScooter || (!string.IsNullOrWhiteSpace(preferredCategory) && preferredCategory.Contains("ga"))),

                WantsUnderbone = !dislikesUnderbone &&
    (explicitlyWantsUnderbone || (!string.IsNullOrWhiteSpace(preferredCategory) && preferredCategory.Contains("so"))),

                WantsManual = !dislikesManual &&
    (explicitlyWantsManual || (!string.IsNullOrWhiteSpace(preferredCategory) && preferredCategory.Contains("con"))),

                DislikesManual = dislikesManual,
                DislikesScooter = dislikesScooter,
                DislikesUnderbone = dislikesUnderbone,

                PrefersMaleStyle = genderPreference.PrefersMaleStyle,
                PrefersFemaleStyle = genderPreference.PrefersFemaleStyle,

                IsOpenConsultation = ShouldUseOpenConsultationMode(intent, conversationProfile, message),

                HeightCm = conversationProfile.HeightCm ?? ExtractHeightCm(message),
                NeedsCompactFit = needsCompactFit,
                NeedsLowSeat = needsLowSeat,
                RequestedStyles = requestedStyles
            };
        }
        private static int ScoreByEngineCc(ProductContext product, RequestProfile profile)
        {
            var score = 0;

            bool is50cc =
                product.EngineCc.HasValue && product.EngineCc.Value <= 50;

            if (!is50cc)
                return 0;

            if (profile.ExplicitlyWants50cc)
            {
                score += 18;
                return score;
            }

            if (profile.IsStudent && !profile.ForWork)
            {
                score += 4;
                return score;
            }

            score -= 22;
            return score;
        }
        private static HashSet<StyleTag> MergeStyles(
            IEnumerable<string> profileStyles,
            HashSet<StyleTag> messageStyles)
        {
            var result = new HashSet<StyleTag>(messageStyles);

            foreach (var style in profileStyles)
            {
                switch (Normalize(style))
                {
                    case "sporty":
                        result.Add(StyleTag.Sporty);
                        break;
                    case "elegant":
                        result.Add(StyleTag.Elegant);
                        break;
                    case "aggressive":
                        result.Add(StyleTag.Aggressive);
                        break;
                    case "compact":
                        result.Add(StyleTag.Compact);
                        break;
                }
            }

            return result;
        }

        private static ProductContext BuildProductContext(ProductSummaryDto product)
        {
            var name = Normalize(product.Ten);
            var brand = Normalize(product.ThuongHieu);
            var category = Normalize(product.Loai);
            var vehicleType = DetectVehicleType(name, category);

            var inferredTags = InferTags(name, brand, category, vehicleType, product.CC);
            var dbTags = ParseTags(product.Tags);

            foreach (var tag in dbTags)
            {
                inferredTags.Add(tag);
            }

            return new ProductContext
            {
                Name = name,
                Brand = brand,
                Category = category,
                VehicleType = vehicleType,
                Tags = inferredTags,
                SeatHeightMm = InferSeatHeightMm(name, category, vehicleType, product.CC, inferredTags),
                Price = product.Gia,
                Stock = product.SoLuong,
                EngineCc = product.CC
            };
        }

        private static HashSet<string> InferTags(
            string name,
            string brand,
            string category,
            VehicleType vehicleType,
            short? cc)
        {
            var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (vehicleType == VehicleType.Scooter)
            {
                tags.Add("di pho");
                tags.Add("linh hoat");
                tags.Add("de dieu khien");
                tags.Add("de di");
            }

            if (vehicleType == VehicleType.Underbone)
            {
                tags.Add("tiet kiem");
                tags.Add("di hoc");
                tags.Add("ben");
                tags.Add("thuc dung");
                tags.Add("trung tinh");
            }

            if (vehicleType == VehicleType.Manual)
            {
                tags.Add("the thao");
                tags.Add("di tour");
                tags.Add("manh me");
                tags.Add("ham ho");
            }

            if (ContainsAny(name, "vision"))
            {
                tags.Add("nu tinh");
                tags.Add("trung tinh");
                tags.Add("de di");
                tags.Add("nho gon");
                tags.Add("thuc dung");
                tags.Add("di pho");
                tags.Add("yen thap");
                tags.Add("de chong chan");
            }

            if (ContainsAny(name, "zip"))
            {
                tags.Add("nu tinh");
                tags.Add("nho gon");
                tags.Add("yen thap");
                tags.Add("de chong chan");
                tags.Add("di pho");
                tags.Add("de di");
                tags.Add("thanh lich");
            }
            if (ContainsAny(name, "attila", "venus"))
            {
                tags.Add("nu tinh");
                tags.Add("thanh lich");
                tags.Add("de di");
                tags.Add("di pho");
                tags.Add("gon");
            }

            if (ContainsAny(name, "shark mini", "shark"))
            {
                tags.Add("nu tinh");
                tags.Add("de di");
                tags.Add("di pho");
                tags.Add("trung tinh");
                tags.Add("gon");
            }
            if (ContainsAny(name, "latte"))
            {
                tags.Add("nu tinh");
                tags.Add("thanh lich");
                tags.Add("de di");
                tags.Add("nhe nhang");
                tags.Add("trung tinh");
                tags.Add("gon");
            }

            if (ContainsAny(name, "grande", "janus"))
            {
                tags.Add("nu tinh");
                tags.Add("thanh lich");
                tags.Add("nhe nhang");
                tags.Add("de di");
                tags.Add("gon");
            }

            if (ContainsAny(name, "lead", "freego"))
            {
                tags.Add("cop rong");
                tags.Add("de do");
                tags.Add("thuc dung");
                tags.Add("di pho");
                tags.Add("trung tinh");
                tags.Add("di lam");
                tags.Add("linh hoat");
                tags.Add("chua do");
            }

            if (ContainsAny(name, "air blade", "vario"))
            {
                tags.Add("the thao");
                tags.Add("ca tinh");
                tags.Add("nam tinh");
                tags.Add("trung tinh");
                tags.Add("dam chac");
                tags.Add("di lam");
            }

            if (ContainsAny(name, "wave", "sirius", "future", "jupiter"))
            {
                tags.Add("tiet kiem");
                tags.Add("di hoc");
                tags.Add("thuc dung");
                tags.Add("trung tinh");
                tags.Add("ben");
                tags.Add("di lam");

                if (ContainsAny(name, "future", "jupiter"))
                {
                    tags.Add("dam chac");
                }
            }

            if (ContainsAny(name, "winner", "exciter"))
            {
                tags.Add("the thao");
                tags.Add("manh me");
                tags.Add("nam tinh");
                tags.Add("ham ho");
            }

            if (ContainsAny(name, "pcx", "sh", "beverly"))
            {
                tags.Add("dam chac");
                tags.Add("to lon");
                tags.Add("sang");
            }

            if (ContainsAny(name, "address"))
            {
                tags.Add("di pho");
                tags.Add("thuc dung");
                tags.Add("trung tinh");
                tags.Add("de di");
            }

            if (ContainsAny(name, "impulse"))
            {
                tags.Add("di pho");
                tags.Add("thuc dung");
                tags.Add("trung tinh");
                tags.Add("ca tinh");
            }

            if (ContainsAny(brand, "yamaha"))
            {
                tags.Add("nang dong");
            }

            if (ContainsAny(category, "ga"))
            {
                tags.Add("de dieu khien");
                tags.Add("xe ga");
            }

            if (ContainsAny(category, "so"))
            {
                tags.Add("xe so");
            }

            if (ContainsAny(category, "con"))
            {
                tags.Add("con tay");
            }

            if (cc.HasValue)
            {
                if (cc.Value <= 125)
                {
                    tags.Add("de di");
                    tags.Add("di pho");
                }

                if (cc.Value >= 150)
                {
                    tags.Add("manh me");
                    tags.Add("dam chac");
                }
            }

            return tags;
        }

        private static decimal? InferSeatHeightMm(
            string name,
            string category,
            VehicleType vehicleType,
            short? cc,
            HashSet<string> tags)
        {
            if (tags.Contains("yen thap") || tags.Contains("de chong chan"))
            {
                return 760m;
            }

            if (ContainsAny(name, "zip", "vision", "latte", "janus"))
            {
                return 760m;
            }

            if (ContainsAny(name, "lead", "freego", "grande"))
            {
                return 770m;
            }

            if (ContainsAny(name, "air blade", "vario"))
            {
                return 780m;
            }

            if (vehicleType == VehicleType.Underbone)
            {
                return 770m;
            }

            if (vehicleType == VehicleType.Manual)
            {
                return 790m;
            }

            if (vehicleType == VehicleType.Scooter)
            {
                return 775m;
            }

            if (cc.HasValue && cc.Value >= 150)
            {
                return 790m;
            }

            return null;
        }

        private static VehicleType DetectVehicleType(string name, string category)
        {
            if (ContainsAny(category, "con", "con tay", "côn", "côn tay") ||
                ContainsAny(name, "exciter", "winner", "husky"))
            {
                return VehicleType.Manual;
            }

            if (ContainsAny(category, "so", "xe so", "số", "xe số") ||
                ContainsAny(name, "wave", "sirius", "jupiter", "future", "galaxy"))
            {
                return VehicleType.Underbone;
            }

            if (ContainsAny(category, "ga", "tay ga", "xe ga") ||
                ContainsAny(name, "vision", "janus", "latte", "lead", "zip", "freego", "grande", "air blade", "vario", "address", "impulse"))
            {
                return VehicleType.Scooter;
            }

            return VehicleType.Unknown;
        }

        private static int? ExtractHeightCm(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return null;
            }

            var patterns = new[]
            {
                @"cao\s*(\d{3})\s*cm",
                @"1m(\d{2})",
                @"m(\d{2})",
                @"(\d{3})\s*cm"
            };

            foreach (var pattern in patterns)
            {
                var match = Regex.Match(message, pattern, RegexOptions.IgnoreCase);
                if (!match.Success)
                {
                    continue;
                }

                if (pattern == @"1m(\d{2})" || pattern == @"m(\d{2})")
                {
                    if (int.TryParse(match.Groups[1].Value, out var sub))
                    {
                        return 100 + sub;
                    }
                }
                else
                {
                    if (int.TryParse(match.Groups[1].Value, out var cm) && cm >= 120 && cm <= 220)
                    {
                        return cm;
                    }
                }
            }

            return null;
        }

        private static HashSet<StyleTag> ExtractRequestedStyles(string message)
        {
            var styles = new HashSet<StyleTag>();

            if (ContainsAffirmativeAny(message, "the thao", "nang dong", "ca tinh", "tre trung"))
            {
                styles.Add(StyleTag.Sporty);
            }

            if (ContainsAffirmativeAny(message, "thanh lich", "nha nhan", "nhe nhang", "sang", "mem mai", "nu tinh"))
            {
                styles.Add(StyleTag.Elegant);
            }

            if (ContainsAffirmativeAny(message, "ham ho", "manh me", "dam", "chat"))
            {
                styles.Add(StyleTag.Aggressive);
            }

            if (ContainsAffirmativeAny(message,
                "nho gon", "gon", "linh hoat", "nguoi nho", "nho con", "dang nguoi nho",
                "de xoay tro", "gon nhe", "xe nho"))
            {
                styles.Add(StyleTag.Compact);
            }

            return styles;
        }

        private static decimal GetPriceDistanceForSort(
    ProductSummaryDto product,
    ParsedIntent intent,
    CustomerPreferenceProfile profile)
        {
            var targetPrice = intent.TargetPrice ?? profile.TargetPrice;
            var minPrice = intent.PriceMin ?? profile.PriceMin;
            var maxPrice = intent.PriceMax ?? profile.PriceMax;
            var filterType = intent.FilterType != PriceFilterType.None
                ? intent.FilterType
                : profile.FilterType;

            if (filterType == PriceFilterType.Around && targetPrice.HasValue)
            {
                return Math.Abs(product.Gia - targetPrice.Value);
            }

            if (maxPrice.HasValue && product.Gia > maxPrice.Value)
            {
                return product.Gia - maxPrice.Value;
            }

            if (minPrice.HasValue && product.Gia < minPrice.Value)
            {
                return minPrice.Value - product.Gia;
            }

            if (targetPrice.HasValue)
            {
                return Math.Abs(product.Gia - targetPrice.Value);
            }

            return 0m;
        }

        private static List<ScoredCandidate> SelectDiverseProducts(List<ScoredCandidate> rankedCandidates, int take)
        {
            var selected = new List<ScoredCandidate>();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var vehicleTypeCount = new Dictionary<VehicleType, int>();

            foreach (var candidate in rankedCandidates)
            {
                if (selected.Count >= take)
                {
                    break;
                }

                if (usedNames.Contains(candidate.Context.Name))
                {
                    continue;
                }

                vehicleTypeCount.TryGetValue(candidate.Context.VehicleType, out var currentTypeCount);

                // tránh top bị dồn quá nhiều cùng 1 kiểu xe khi còn lựa chọn khác tốt gần tương đương
                if (selected.Count >= 2 && currentTypeCount >= 2)
                {
                    var alternativeExists = rankedCandidates.Any(x =>
                        !usedNames.Contains(x.Context.Name) &&
                        x.Context.VehicleType != candidate.Context.VehicleType &&
                        x.Score >= candidate.Score - 6);

                    if (alternativeExists)
                    {
                        continue;
                    }
                }

                selected.Add(candidate);
                usedNames.Add(candidate.Context.Name);

                if (!vehicleTypeCount.ContainsKey(candidate.Context.VehicleType))
                {
                    vehicleTypeCount[candidate.Context.VehicleType] = 0;
                }

                vehicleTypeCount[candidate.Context.VehicleType]++;
            }

            return selected;
        }

        private static bool ContainsAny(string text, params string[] keywords)
        {
            var normalized = Normalize(text);

            foreach (var keyword in keywords)
            {
                var key = Normalize(keyword);
                if (!string.IsNullOrWhiteSpace(key) && normalized.Contains(key))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsAffirmativeAny(string text, params string[] keywords)
        {
            var normalized = Normalize(text);

            foreach (var keyword in keywords)
            {
                var key = Normalize(keyword);

                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (!HasWholePhrase(normalized, key))
                {
                    continue;
                }

                if (IsNegatedPhrase(normalized, key))
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private static bool IsNegatedPhrase(string text, string phrase)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(phrase))
            {
                return false;
            }

            var escaped = Regex.Escape(phrase.Trim());
            var patterns = new[]
            {
                $@"\b(khong|ko|k|chua|dung|tranh|ne|bo)\s+(can\s+|muon\s+|thich\s+|uu\s+tien\s+|chon\s+|lay\s+|cho\s+|goi\s+y\s+|de\s+xuat\s+)?(xe\s+)?{escaped}\b",
                $@"\b(khong\s+phai|ko\s+phai|khong\s+hop|khong\s+nen)\s+(xe\s+)?{escaped}\b",
                $@"\b{escaped}\s+(thi\s+)?(khong|ko|chua)\b"
            };

            return patterns.Any(pattern => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase));
        }

        private static bool HasWholePhrase(string text, string phrase)
        {
            return Regex.IsMatch(
                text,
                $@"(?<!\p{{L}}|\p{{N}}){Regex.Escape(phrase.Trim())}(?!\p{{L}}|\p{{N}})",
                RegexOptions.IgnoreCase);
        }
        private static (bool PrefersMaleStyle, bool PrefersFemaleStyle) ResolveGenderPreference(
    string message,
    string? target,
    CustomerPreferenceProfile? profile)
        {
            var normalizedMessage = Normalize(message);
            var normalizedTarget = Normalize(target);
            var normalizedProfileTarget = Normalize(profile?.Target);

            bool explicitMale =
                ContainsAny(normalizedTarget, "nam") ||
                ContainsAffirmativeAny(normalizedMessage,
                    "cho nam",
                    "xe cho nam",
                    "tu van xe cho nam",
                    "tu van cho nam",
                    "nam di lam",
                    "nam di pho");

            bool explicitFemale =
                ContainsAny(normalizedTarget, "nu") ||
                ContainsAffirmativeAny(normalizedMessage,
                    "cho nu",
                    "xe cho nu",
                    "tu van xe cho nu",
                    "tu van cho nu",
                    "nu di lam",
                    "nu di pho",
                    "cho phai nu");

            // ưu tiên target mới nếu câu có dạng phủ định rồi đổi sang target mới
            if (normalizedMessage.Contains("khong phai nu") && explicitMale)
                return (true, false);

            if (normalizedMessage.Contains("khong phai nam") && explicitFemale)
                return (false, true);

            if (explicitMale && !explicitFemale)
                return (true, false);

            if (explicitFemale && !explicitMale)
                return (false, true);

            if (ContainsAny(normalizedProfileTarget, "nam"))
                return (true, false);

            if (ContainsAny(normalizedProfileTarget, "nu"))
                return (false, true);

            return (
                profile?.PrefersMaleStyle == true,
                profile?.PrefersFemaleStyle == true
            );
        }

        private static bool ContainsAny(IEnumerable<string> texts, params string[] keywords)
        {
            foreach (var text in texts)
            {
                if (ContainsAny(text, keywords))
                {
                    return true;
                }
            }

            return false;
        }

        private static string Normalize(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var value = text.Trim().ToLowerInvariant();

            value = value
                .Replace("đ", "d")
                .Replace("riệu", "trieu")
                .Replace("triệu", "trieu")
                .Replace("triệu", "trieu")
                .Replace("_", " ")
                .Replace("  ", " ");

            value = RemoveVietnameseSigns(value);

            while (value.Contains("  "))
            {
                value = value.Replace("  ", " ");
            }

            return value;
        }

        private static string RemoveVietnameseSigns(string text)
        {
            var map = new Dictionary<char, char>
            {
                ['à'] = 'a',
                ['á'] = 'a',
                ['ạ'] = 'a',
                ['ả'] = 'a',
                ['ã'] = 'a',
                ['â'] = 'a',
                ['ầ'] = 'a',
                ['ấ'] = 'a',
                ['ậ'] = 'a',
                ['ẩ'] = 'a',
                ['ẫ'] = 'a',
                ['ă'] = 'a',
                ['ằ'] = 'a',
                ['ắ'] = 'a',
                ['ặ'] = 'a',
                ['ẳ'] = 'a',
                ['ẵ'] = 'a',
                ['è'] = 'e',
                ['é'] = 'e',
                ['ẹ'] = 'e',
                ['ẻ'] = 'e',
                ['ẽ'] = 'e',
                ['ê'] = 'e',
                ['ề'] = 'e',
                ['ế'] = 'e',
                ['ệ'] = 'e',
                ['ể'] = 'e',
                ['ễ'] = 'e',
                ['ì'] = 'i',
                ['í'] = 'i',
                ['ị'] = 'i',
                ['ỉ'] = 'i',
                ['ĩ'] = 'i',
                ['ò'] = 'o',
                ['ó'] = 'o',
                ['ọ'] = 'o',
                ['ỏ'] = 'o',
                ['õ'] = 'o',
                ['ô'] = 'o',
                ['ồ'] = 'o',
                ['ố'] = 'o',
                ['ộ'] = 'o',
                ['ổ'] = 'o',
                ['ỗ'] = 'o',
                ['ơ'] = 'o',
                ['ờ'] = 'o',
                ['ớ'] = 'o',
                ['ợ'] = 'o',
                ['ở'] = 'o',
                ['ỡ'] = 'o',
                ['ù'] = 'u',
                ['ú'] = 'u',
                ['ụ'] = 'u',
                ['ủ'] = 'u',
                ['ũ'] = 'u',
                ['ư'] = 'u',
                ['ừ'] = 'u',
                ['ứ'] = 'u',
                ['ự'] = 'u',
                ['ử'] = 'u',
                ['ữ'] = 'u',
                ['ỳ'] = 'y',
                ['ý'] = 'y',
                ['ỵ'] = 'y',
                ['ỷ'] = 'y',
                ['ỹ'] = 'y'
            };

            var chars = text.Select(c => map.ContainsKey(c) ? map[c] : c).ToArray();
            return new string(chars);
        }

        private static HashSet<string> ParseTags(string? tags)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(tags))
            {
                return result;
            }

            var parts = tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            foreach (var part in parts)
            {
                var normalized = Normalize(part);
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    result.Add(normalized);
                }
            }

            return result;
        }
        private static bool LooksLikeRemoveFuelHungryRequest(string message)
        {
            var text = Normalize(message);

            bool mentionsFuelHungry =
                text.Contains("hao xang") ||
                text.Contains("ton xang") ||
                text.Contains("an xang") ||
                text.Contains("ngon xang");

            bool wantsRemove =
                text.Contains("bo") ||
                text.Contains("loai") ||
                text.Contains("ne") ||
                text.Contains("khong chon") ||
                text.Contains("khong lay");

            return mentionsFuelHungry && wantsRemove;
        }

        private static bool LooksLikePickBestOnlyRequest(string message)
        {
            var text = Normalize(message);

            return
                text.Contains("chon 1") ||
                text.Contains("chon mot") ||
                text.Contains("1 xe tot nhat") ||
                text.Contains("mot xe tot nhat") ||
                text.Contains("xe tot nhat") ||
                text.Contains("mau tot nhat") ||
                text.Contains("chot 1") ||
                text.Contains("chot mot");
        }

        private static HashSet<string> GetPreviousRecommendedProductNames(CustomerPreferenceProfile profile)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (profile == null)
                return names;

            void AddRange(IEnumerable<string>? source)
            {
                if (source == null)
                    return;

                foreach (var name in source)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                        names.Add(name.Trim());
                }
            }

            AddRange(profile.CurrentRecommendedProducts);
            AddRange(profile.LastRecommendedProducts);
            AddRange(profile.BaseRecommendedProducts);
            AddRange(profile.LastMentionedProducts);
            AddRange(profile.LastComparedProducts);
            return names;
        }

        private static bool IsFuelEfficientProduct(ProductSummaryDto product)
        {
            var name = Normalize(product.Ten);
            var tags = Normalize(product.Tags);
            var category = Normalize(product.Loai);

            if (tags.Contains("tiet kiem") ||
                tags.Contains("it ton xang") ||
                tags.Contains("fuel saving"))
            {
                return true;
            }

            if (ContainsAny(name,
                "vision",
                "freego",
                "janus",
                "zip",
                "address",
                "lead",
                "wave",
                "future",
                "sirius"))
            {
                return true;
            }

            if (product.CC.HasValue && product.CC.Value <= 125 &&
                !ContainsAny(name, "winner", "exciter", "raider", "sh", "pcx"))
            {
                return true;
            }

            return category.Contains("ga") && product.CC.HasValue && product.CC.Value <= 125;
        }
        private sealed class ScoredCandidate
        {
            public ProductSummaryDto Product { get; set; } = new ProductSummaryDto();
            public ProductContext Context { get; set; } = new ProductContext();
            public int Score { get; set; }
            public decimal PriceDistance { get; set; }
        }

        private sealed class ProductContext
        {
            public string Name { get; set; } = string.Empty;
            public string Brand { get; set; } = string.Empty;
            public string Category { get; set; } = string.Empty;
            public VehicleType VehicleType { get; set; } = VehicleType.Unknown;
            public HashSet<string> Tags { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public decimal? SeatHeightMm { get; set; }
            public decimal Price { get; set; }
            public int Stock { get; set; }
            public short? EngineCc { get; set; }
        }

        private sealed class RequestProfile
        {
            public string RawMessage { get; set; } = string.Empty;
            public string? PreferredCategory { get; set; }
            public string? PreferredBrand { get; set; }
            public bool IsStudent { get; set; }
            public bool ForSchool { get; set; }
            public bool ForWork { get; set; }
            public bool ForCity { get; set; }
            public bool ForTour { get; set; }
            public bool WantsEasyControl { get; set; }
            public bool WantsFuelSaving { get; set; }
            public bool WantsLargeStorage { get; set; }
            public bool WantsScooter { get; set; }
            public bool WantsUnderbone { get; set; }
            public bool WantsManual { get; set; }
            public bool DislikesManual { get; set; }
            public bool DislikesScooter { get; set; }
            public bool DislikesUnderbone { get; set; }
            public bool PrefersMaleStyle { get; set; }
            public bool PrefersFemaleStyle { get; set; }
            public bool IsOpenConsultation { get; set; }
            public int? HeightCm { get; set; }
            public bool NeedsCompactFit { get; set; }
            public bool NeedsLowSeat { get; set; }
            public bool ExplicitlyWants50cc { get; set; }
            public HashSet<StyleTag> RequestedStyles { get; set; } = new HashSet<StyleTag>();
        }

        private enum VehicleType
        {
            Unknown = 0,
            Scooter = 1,
            Underbone = 2,
            Manual = 3
        }

        private enum StyleTag
        {
            Sporty = 1,
            Elegant = 2,
            Aggressive = 3,
            Compact = 4
        }
    }
}