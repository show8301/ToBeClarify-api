using ToBeClarify.Api.Services.Menu;
using System.Text.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using ToBeClarify.Api.Auth;
using ToBeClarify.Api.Exceptions;
using ToBeClarify.Api.Infrastructure;
using ToBeClarify.Api.Models.Dtos;
using ToBeClarify.Api.Models.Entities;
using ToBeClarify.Api.Repositories.Ordering;
using ToBeClarify.Api.Services.Client.Menu;
using ToBeClarify.Api.Services.Client.Rooms;
using ToBeClarify.Api.Services.Client.Shared;
using ToBeClarify.Api.Services.Client.Staff;
using ToBeClarify.Api.Services.Customers;

namespace ToBeClarify.Api.Services.Ordering;

public sealed partial class OrderingService : IOrderingService
{
    private static readonly int[] DefaultTipPresetAmounts = [50, 100, 200, 500];
    private static readonly TimeSpan TaiwanOffset = TimeSpan.FromHours(8);
    private readonly IOrderingRepository _repository;
    private readonly IOrderingTokenService _tokens;
    private readonly IMenuService _menuService;
    private readonly IRoomService _roomService;
    private readonly IStaffService _staffService;
    private readonly IAppClock _clock;
    private readonly MenuQuoteService _quotes;
    private readonly IConfiguration _configuration;
    private readonly IBusinessDayContext _businessDay;
    private readonly BusinessDayPlanService _plans;
    private readonly OrderingFinanceRepository _finance;
    private readonly CustomerIdentityService _customerIdentity;

    public OrderingService(IOrderingRepository repository, IOrderingTokenService tokens,
        IMenuService menuService, IRoomService roomService, IStaffService staffService, IAppClock clock, MenuQuoteService quotes, IConfiguration configuration, IBusinessDayContext businessDay, BusinessDayPlanService plans, OrderingFinanceRepository finance, CustomerIdentityService customerIdentity)
    {
        _repository = repository;
        _tokens = tokens;
        _menuService = menuService;
        _roomService = roomService;
        _staffService = staffService;
        _clock = clock;
        _quotes = quotes;
        _configuration = configuration;
        _businessDay = businessDay;
        _plans = plans;
        _finance = finance;
        _customerIdentity = customerIdentity;
    }

    public async Task<OrderSessionIssuedDto> CreateSessionAsync(CreateOrderSessionRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        // Off during the compatibility window. Enable only after phase 2 and
        // the confirmed Web client are deployed; an old request is not a receipt.
        if (_configuration.GetValue<bool>("OrderingAdmission:RequireConfirmedCreation"))
            throw new ConflictException("請更新工作台，確認入場收款後再開立點餐碼。", "ADMISSION_CLIENT_UPGRADE_REQUIRED");
        var identity = CharacterIdentity.Parse(request.GameId, request.ServerName,
            _configuration.GetValue<bool>("OrderingIdentity:RequireServerForNewSessions"));
        var gameId = identity.GameId;
        if (!string.IsNullOrWhiteSpace(request.CustomerUid) && !CustomerIdentityService.IsManager(actor))
            throw new ForbiddenException("連結既有 UID 需要管理員核對顧客。", "CUSTOMER_LINK_FORBIDDEN");
        if (!string.IsNullOrWhiteSpace(request.CustomerUid))
            _ = await _customerIdentity.ResolveUid(request.CustomerUid, cancellationToken);
        var settings = await _repository.GetSettingsAsync(cancellationToken);
        var context = await ResolveBusinessContextAsync(settings, _clock.LocalDateTime, cancellationToken);
        var day = context.CurrentBusinessDate
            ?? throw new BusinessException("今日尚未執行開店，無法開立點餐碼。", "BUSINESS_PERIOD_NOT_OPEN");
        if (await _repository.GetSessionByGameIdAsync(gameId, day, cancellationToken) is not null)
            throw new BusinessException("此顧客今天已有點餐碼，請使用尋回功能。", "ORDER_SESSION_EXISTS");
        var id = NewId();
        var token = _tokens.Create(id, gameId, day);
        var shortCode = _tokens.CreateShortCode();
        var recoveryCode = _tokens.CreateRecoveryCode();
        var now = _clock.LocalDateTime;
        var row = new OrderSessionRow
        {
            Id = id,
            GameId = gameId,
            CustomerName = string.IsNullOrWhiteSpace(request.CustomerName) ? identity.CharacterName : request.CustomerName.Trim(),
            BusinessDate = day.ToDateTime(TimeOnly.MinValue),
            BusinessPeriodId = context.BusinessPeriodId,
            FlowVersion = context.FlowVersion,
            AccessTokenHash = _tokens.Hash(token),
            ShortCodeHash = _tokens.Hash(shortCode),
            RecoveryCodeHash = _tokens.Hash(recoveryCode),
            RecoveryCodeIssuedAt = now,
            RecoveryCodeVersion = 1,
            MaxNominatedStaff = request.MaxNominatedStaff ?? 1,
            PrepaidMealCredit = settings.MinimumMealCredit,
            RemainingMealCredit = settings.MinimumMealCredit,
            SessionStatus = "active",
            CreatedAt = now
        };
        await _repository.CreateSessionAsync(row, ActorId(actor), cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.CustomerUid))
            await _customerIdentity.LinkFromAdmin(id, new LinkCustomerProfileRequest { CustomerUid = request.CustomerUid }, actor, cancellationToken);
        else
            await _customerIdentity.LinkFromOrdering(id, gameId, ActorId(actor), cancellationToken);
        return Issued(row, token, shortCode, recoveryCode);
    }

    public async Task<OrderSessionIssuedDto> RotateSessionCredentialsAsync(string sessionId, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        var session = await GetSessionByIdAsync(sessionId, cancellationToken);
        EnsureAccessible(session);
        var period = await _repository.GetBusinessPeriodByDateAsync(DateOnly.FromDateTime(session.BusinessDate),
            cancellationToken);
        if (period?.SettledAt is not null)
            throw new BusinessException("此營業日已完成結算，點餐碼只能查看既有訂單。", "BUSINESS_PERIOD_SETTLED");
        var token = _tokens.Create(session.Id, session.GameId, DateOnly.FromDateTime(session.BusinessDate));
        var shortCode = _tokens.CreateShortCode();
        var recoveryCode = _tokens.CreateRecoveryCode();
        await _repository.RotateSessionCredentialsAsync(session.Id, _tokens.Hash(token), _tokens.Hash(recoveryCode),
            _tokens.Hash(shortCode), _clock.LocalDateTime, cancellationToken);
        return Issued(session, token, shortCode, recoveryCode);
    }

    public async Task<OrderSessionDto> UpdateSessionAsync(string sessionId, UpdateOrderSessionRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        _ = await GetSessionByIdAsync(sessionId, cancellationToken);
        await _repository.UpdateSessionAsync(sessionId,
            string.IsNullOrWhiteSpace(request.CustomerName) ? null : request.CustomerName.Trim(),
            request.MaxNominatedStaff, request.RemainingMealCredit, request.Status,
            ActorId(actor), ActorRole(actor),
            _clock.LocalDateTime, cancellationToken);
        return MapSession(await GetSessionByIdAsync(sessionId, cancellationToken));
    }

    public async Task<OrderSessionAccessDto> AccessSessionAsync(string token, CancellationToken cancellationToken)
    {
        var session = await ValidateTokenAsync(token, cancellationToken);
        await _repository.RotateSessionCredentialsAsync(session.Id, session.AccessTokenHash, null,
            null, _clock.LocalDateTime, cancellationToken);
        return new OrderSessionAccessDto(MapSession(session), MapSettings(await _repository.GetSettingsAsync(cancellationToken)),
            await ResolveSessionBusinessContextAsync(session, cancellationToken));
    }

    public async Task<OrderSessionIssuedDto> RecoverSessionAsync(RecoverOrderSessionRequest request,
        CancellationToken cancellationToken)
    {
        // No fallback from a qualified identity to a same-name legacy session.
        // Bare-name recovery is retained only for explicitly selected old data.
        var gameId = CharacterIdentity.Parse(request.GameId, request.ServerName).GameId;
        var context = await ResolveBusinessContextAsync(await _repository.GetSettingsAsync(cancellationToken),
            _clock.LocalDateTime, cancellationToken);
        var day = context.CurrentBusinessDate ?? context.ReferenceBusinessDate;
        var session = await _repository.GetSessionByGameIdAsync(gameId, day, cancellationToken)
            ?? throw new BusinessException("找不到今天的點餐資料，請洽店員。", "ORDER_SESSION_NOT_FOUND");
        EnsureAccessible(session);
        var expected = Convert.FromHexString(session.RecoveryCodeHash);
        var provided = Convert.FromHexString(_tokens.Hash(request.RecoveryCode));
        if (!CryptographicOperations.FixedTimeEquals(expected, provided))
            throw new BusinessException("店員協助碼不正確。", "ORDER_RECOVERY_CODE_INVALID");
        var token = _tokens.Create(session.Id, session.GameId, day);
        var shortCode = _tokens.CreateShortCode();
        await _repository.RotateSessionCredentialsAsync(session.Id, _tokens.Hash(token), null,
            _tokens.Hash(shortCode), _clock.LocalDateTime, cancellationToken);
        return Issued(session, token, shortCode, request.RecoveryCode);
    }

    public async Task<OrderCatalogDto> GetCatalogAsync(string token, CancellationToken cancellationToken)
    {
        var session = await ValidateTokenAsync(token, cancellationToken);
        return await GetCatalogForBusinessDateAsync(DateOnly.FromDateTime(session.BusinessDate), cancellationToken);
    }

    public async Task<OrderCatalogDto> GetAdminCatalogAsync(DateOnly? businessDate, CancellationToken cancellationToken)
    {
        var settings = await _repository.GetSettingsAsync(cancellationToken);
        var context = await ResolveBusinessContextAsync(settings, _clock.LocalDateTime, cancellationToken);
        return await GetCatalogForBusinessDateAsync(businessDate ?? context.ReferenceBusinessDate, cancellationToken);
    }

    private async Task<OrderCatalogDto> GetCatalogForBusinessDateAsync(DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        var settingsTask = _repository.GetSettingsAsync(cancellationToken);
        var menuTask = _menuService.GetMenuAsync(cancellationToken, true);
        var staffTask = _staffService.GetStaffAsync(null, cancellationToken, businessDate);
        var roomsTask = _roomService.GetRoomsAsync(cancellationToken);
        await Task.WhenAll(settingsTask, menuTask, staffTask, roomsTask);
        return new OrderCatalogDto(MapSettings(await settingsTask), await menuTask, await staffTask,
            (await roomsTask).Rooms);
    }

    public async Task<MenuQuoteDto> QuoteOrderAsync(string token, SubmitOrderRequest request, CancellationToken cancellationToken)
    {
        if (request.Backfill is not null) throw new ForbiddenException("補登須由後台店員執行。", "ORDER_BACKFILL_ADMIN_REQUIRED");
        if (request.IsManagerTransfer) throw new ForbiddenException("轉單須由經理建立。", "MANAGER_TRANSFER_REQUIRED");
        var session = await ValidateTokenAsync(token, cancellationToken);
        var order = await BuildOrderAsync(session, request, cancellationToken);
        return await _quotes.CreateAsync(session, request, order, cancellationToken);
    }

    public async Task<OrderDto> SubmitOrderAsync(string token, SubmitOrderRequest request, CancellationToken cancellationToken)
    {
        if (request.Backfill is not null) throw new ForbiddenException("補登須由後台店員執行。", "ORDER_BACKFILL_ADMIN_REQUIRED");
        if (request.IsManagerTransfer) throw new ForbiddenException("轉單須由經理建立。", "MANAGER_TRANSFER_REQUIRED");
        var session = await ValidateTokenAsync(token, cancellationToken);
        var existing = await _quotes.ExistingOrderAsync(session.Id, request.QuoteToken, cancellationToken);
        if (existing is not null)
            return (await MapOrdersAsync(await _repository.GetOrderAsync(existing, cancellationToken), cancellationToken)).Single();
        // Enable enforcement after Web dev -> main promotion; legacy production clients
        // must remain usable while the API and Web are released independently.
        if (_configuration.GetValue<bool>("Menu:RequireQuote") && request.Meals.Count > 0 && string.IsNullOrWhiteSpace(request.QuoteToken))
            throw new ConflictException("請先取得最新報價並確認訂單。", "MENU_QUOTE_REQUIRED");
        var order = await BuildOrderAsync(session, request, cancellationToken);
        await _quotes.ValidateAsync(session.Id, request, order, cancellationToken);
        var id = await _repository.CreateOrderAsync(order with { QuoteId = request.QuoteToken, QuoteFingerprint = MenuQuoteService.Fingerprint(order) }, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(id, cancellationToken), cancellationToken)).Single();
    }

    public async Task<MenuQuoteDto> QuoteAdminOrderAsync(string sessionId, SubmitOrderRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        ValidateManagerTransfer(request, actor);
        var session = await GetSessionByIdAsync(sessionId, cancellationToken);
        var order = await BuildAdminOrderAsync(session, request, cancellationToken);
        return await _quotes.CreateAsync(session, request, order, cancellationToken);
    }

    public async Task<OrderDto> SubmitAdminOrderAsync(string sessionId, SubmitOrderRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        ValidateManagerTransfer(request, actor);
        if (request.Backfill is not null && string.IsNullOrWhiteSpace(request.QuoteToken))
            throw new ConflictException("補登請先預覽原成交金額與帳款，再確認送出。", "MENU_QUOTE_REQUIRED");
        var session = await GetSessionByIdAsync(sessionId, cancellationToken);
        if (request.Backfill is not null)
        {
            var prior = await _repository.FindOrderBackfillAsync(session.Id, request.Backfill.OperationId,
                OrderBackfillPolicy.PayloadHash(request), cancellationToken);
            if (prior is not null)
                return (await MapOrdersAsync(await _repository.GetOrderAsync(prior, cancellationToken), cancellationToken)).Single();
        }
        var existing = request.Backfill is null
            ? await _quotes.ExistingOrderAsync(session.Id, request.QuoteToken, cancellationToken) : null;
        if (existing is not null)
            return (await MapOrdersAsync(await _repository.GetOrderAsync(existing, cancellationToken), cancellationToken)).Single();
        if (_configuration.GetValue<bool>("Menu:RequireQuote") && request.Meals.Count > 0 &&
            string.IsNullOrWhiteSpace(request.QuoteToken))
            throw new ConflictException("請先取得最新報價並確認訂單。", "MENU_QUOTE_REQUIRED");
        var order = await BuildAdminOrderAsync(session, request, cancellationToken);
        await _quotes.ValidateAsync(session.Id, request, order, cancellationToken);
        var id = await _repository.CreateOrderAsync(order with {
            QuoteId = request.QuoteToken,
            QuoteFingerprint = MenuQuoteService.Fingerprint(order),
            ActorType = request.IsManagerTransfer ? "manager_transfer" : "staff",
            ActorId = ActorId(actor),
            ActorRole = ActorRole(actor),
            Backfill = request.Backfill,
            BackfillPayloadHash = request.Backfill is null ? null : OrderBackfillPolicy.PayloadHash(request),
            BackfillDuplicateHash = request.Backfill is null ? null : OrderBackfillPolicy.DuplicateHash(request)
        }, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(id, cancellationToken), cancellationToken)).Single();
    }

    private static void ValidateManagerTransfer(SubmitOrderRequest request, ClaimsPrincipal actor)
    {
        if (!request.IsManagerTransfer) return;
        if (ActorRole(actor) is not (AdminRole.Manager or AdminRole.Developer))
            throw new ForbiddenException("轉單須由經理建立。", "MANAGER_TRANSFER_REQUIRED");
        if (request.Nominations.Count == 0 || request.Meals.Count > 0 || request.Rooms.Count > 0 || request.Tips.Count > 0)
            throw new BusinessException("轉單請求只包含新指名需求。", "MANAGER_TRANSFER_NOMINATION_REQUIRED");
    }

    private async Task<NewOrderAggregate> BuildAdminOrderAsync(OrderSessionRow session, SubmitOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Backfill is not null)
        {
            if (request.IsManagerTransfer)
                throw new BusinessException("轉單不可與已成交補登混用。", "ORDER_BACKFILL_TRANSFER_INVALID");
            var period = await _repository.GetBusinessPeriodByDateAsync(DateOnly.FromDateTime(session.BusinessDate), cancellationToken);
            OrderBackfillPolicy.Validate(request.Backfill, session, period, _clock.LocalDateTime);
        }
        NewOrderAggregate order;
        try { order = await BuildOrderAsync(session, request, cancellationToken, allowStaffAssist: true); }
        catch (OverflowException)
        {
            throw new BusinessException("訂單總額超過可處理範圍，請核對金額與數量。", "ORDER_AMOUNT_OUT_OF_RANGE");
        }
        // The manager has already agreed to take this request; the designated person still responds normally.
        return request.IsManagerTransfer ? order with { StoreConfirmationStatus = "approved" } : order;
    }

    private async Task<NewOrderAggregate> BuildOrderAsync(OrderSessionRow session, SubmitOrderRequest request,
        CancellationToken cancellationToken, bool allowStaffAssist = false)
    {
        if (request.Meals.Count + request.Nominations.Count + request.Rooms.Count + request.Tips.Count == 0)
            throw new BusinessException("本次點餐尚未加入任何項目。", "ORDER_EMPTY");
        if (request.Backfill is null && request.Nominations.Select(item => item.StaffId).Distinct(StringComparer.Ordinal).Count() > session.MaxNominatedStaff)
            throw new BusinessException($"本次最多可同時指名 {session.MaxNominatedStaff} 位店員。", "NOMINATION_LIMIT_EXCEEDED");
        if (request.Nominations.GroupBy(item => item.StaffId, StringComparer.Ordinal).Any(group => group.Count() > 1))
            throw new BusinessException("同一張訂單每位店員只能選擇一項服務；追加時數請另開新訂單。", "NOMINATION_STAFF_DUPLICATED");

        var settings = await _repository.GetSettingsAsync(cancellationToken);
        var now = _clock.LocalDateTime;
        var backfill = request.Backfill;
        var submission = backfill is null
            ? await ResolveSubmissionAsync(session, cancellationToken, allowStaffAssist)
            : new SubmissionContext(await ResolveSessionBusinessContextAsync(session, cancellationToken), "staff_only", false);
        var backfillPeriod = backfill is null ? null : await _repository.GetBusinessPeriodByDateAsync(
            DateOnly.FromDateTime(session.BusinessDate), cancellationToken);
        var businessContext = submission.Context;
        var businessDate = DateOnly.FromDateTime(session.BusinessDate);
        var intakeMode = submission.IntakeMode;
        var requiresStoreConfirmation = submission.RequiresStoreConfirmation;
        if (backfill is null && request.Nominations.Count > 0 && settings.NominationPausedUntil is { } pausedUntil && pausedUntil > now)
            throw new BusinessException("目前暫停受理指名服務，請稍後再試。", "NOMINATION_PAUSED");

        var orderId = NewId();
        var items = new List<NewOrderItem>();
        var nominees = new List<NewOrderNominee>();
        var rooms = new List<NewOrderRoom>();
        var tips = new List<NewOrderTip>();
        var sort = 0;
        var mealSubtotal = 0;

        var menu = await _menuService.GetMenuAsync(cancellationToken, true);
        var menuLines = new List<MenuLineSnapshot>();
        foreach (var line in request.Meals)
        {
            var snapshot = MenuQuoteService.ResolveLine(menu, line);
            if (backfill is not null && line.UnitPrice.HasValue)
                snapshot = snapshot with { UnitPrice = line.UnitPrice.Value };
            var isChampagne = snapshot.EventCategories.Contains("champagne_tower");
            var recipientId = string.IsNullOrWhiteSpace(line.RecipientStaffId) ? null : line.RecipientStaffId.Trim();
            if (!isChampagne && recipientId is not null)
                throw new BusinessException("只有香檳塔可以指定贈送店員。", "MENU_RECIPIENT_NOT_ALLOWED");
            var recipientName = recipientId is null ? null :
                (await _repository.GetStaffNameAsync(recipientId, cancellationToken)
                    ?? throw new BusinessException("找不到香檳塔贈送店員。", "CHAMPAGNE_RECIPIENT_NOT_FOUND"));
            snapshot = snapshot with { RecipientStaffId = recipientId, RecipientStaffName = recipientName };
            menuLines.Add(snapshot);
            var total = checked(snapshot.UnitPrice * line.Quantity);
            if (!isChampagne) mealSubtotal = checked(mealSubtotal + total);
            items.Add(new NewOrderItem(NewId(), line.Kind == "set" ? "menu_set" : "menu_item", snapshot.ReferenceId,
                null, snapshot.Name, snapshot.UnitPrice, line.Quantity, null, null, total, "fixed", sort++)
            {
                IsChampagneTower = isChampagne, RecipientStaffId = recipientId, RecipientStaffName = recipientName
            });
        }

        foreach (var line in request.Nominations)
        {
            var staffId = Required(line.StaffId, "STAFF_ID_REQUIRED");
            var mode = line.Mode == "companionship" ? "companionship" : "service";
            var startsAt = ToTaiwanDateTime(line.RequestedStartsAt);
            if (backfill is null && startsAt < now)
                throw new BusinessException("指名開始時間不可早於目前時間。", "NOMINATION_START_IN_PAST");
            var staff = await _repository.GetStaffNominationAsync(staffId, businessDate,
                startsAt, cancellationToken);
            if (staff is null || (backfill is null && (!staff.IsWorkingToday || !staff.StaffIsNominatable)))
                throw new BusinessException("此店員目前無法指名。", "NOMINATION_UNAVAILABLE");
            StaffOfferRow? offer = null;
            if (mode == "service")
            {
                offer = await _repository.GetStaffOfferAsync(staffId,
                    Required(line.ServiceId, "SERVICE_ID_REQUIRED"), businessDate, cancellationToken);
                if (offer is null || (backfill is null && (!offer.StaffIsNominatable || !offer.ServiceIsEnabled))
                    || (!offer.Price.HasValue && !(backfill is not null && line.ServiceUnitPrice.HasValue)))
                    throw new BusinessException("此服務目前無法指名。", "NOMINATION_UNAVAILABLE");
            }
            var coveredMinutes = checked(line.SegmentCount * settings.SegmentMinutes);
            var serviceDuration = offer?.DurationMinutes is > 0 ? offer.DurationMinutes.Value : coveredMinutes;
            var requiredSegments = (int)Math.Ceiling(serviceDuration / (double)settings.SegmentMinutes);
            if (line.SegmentCount < requiredSegments)
                throw new BusinessException($"{offer?.ServiceName ?? "純陪伴"} 需要至少 {requiredSegments} 節，才能完整覆蓋 {serviceDuration} 分鐘。",
                    "NOMINATION_SEGMENTS_INSUFFICIENT");
            // Slots are sold in whole segments. A 30-minute service therefore reserves
            // the staff for the full 40-minute two-segment window before their buffer.
            var serviceEnds = backfill is null ? startsAt.AddMinutes(coveredMinutes)
                : BackfillServiceEnd(startsAt, line.ActualEndsAt, backfillPeriod!, now);
            var busyUntil = backfill is null ? serviceEnds.AddMinutes(Math.Max(0, staff.BufferMinutes)) : serviceEnds;
            if (businessContext.ActualOpenedAt is { } actualOpenedAt &&
                busyUntil > actualOpenedAt.AddHours(48).DateTime)
                throw new BusinessException("指名時段不可超出本營業期最長 48 小時範圍。",
                    "NOMINATION_OUTSIDE_BUSINESS_PERIOD_LIMIT");
            if (backfill is null && businessContext.ProjectedCloseAt is { } projectedClose && busyUntil > projectedClose.DateTime)
                requiresStoreConfirmation = true;
            if (backfill is null && await _repository.IsStaffBusyAsync(staff.StaffId, startsAt, busyUntil, cancellationToken))
                throw new BusinessException($"{staff.StaffName} 在所選時段已忙碌，請改選時段。", "STAFF_TIME_CONFLICT");

            var baseItemId = NewId();
            var basePrice = backfill is not null ? line.BaseUnitPrice ?? settings.BaseNominationFee : settings.BaseNominationFee;
            var baseTotal = checked(basePrice * line.SegmentCount);
            items.Add(new NewOrderItem(baseItemId, "nomination_base", staff.StaffId, null,
                $"{staff.StaffName}｜基礎指名費", basePrice, line.SegmentCount,
                line.SegmentCount, coveredMinutes, baseTotal, "per_segment", sort++));

            if (offer is not null)
            {
                var perService = backfill is not null && line.ServiceUnitPrice.HasValue ? line.ServiceUnitPrice.Value
                    : checked(offer.Price!.Value + Math.Max(0, line.ParticipantCount - 1) * (offer.AdditionalPersonPrice ?? 0));
                var serviceTotal = offer.DurationMinutes is > 0 ? perService : checked(perService * line.SegmentCount);
                items.Add(new NewOrderItem(NewId(), "staff_service", offer.ServiceId, baseItemId,
                    $"{offer.StaffName}｜{offer.ServiceName}", perService,
                    offer.DurationMinutes is > 0 ? 1 : line.SegmentCount, line.SegmentCount, serviceDuration,
                    serviceTotal, offer.DurationMinutes is > 0 ? "fixed_duration" : "per_segment", sort++));
            }
            nominees.Add(new NewOrderNominee(NewId(), staff.StaffId, staff.StaffName, offer?.ServiceId,
                offer?.ServiceName ?? "純陪伴", mode, line.SegmentCount, serviceDuration, settings.SegmentMinutes,
                coveredMinutes, Math.Max(0, staff.BufferMinutes), startsAt, serviceEnds, busyUntil));
        }

        foreach (var line in request.Rooms)
        {
            var roomId = Required(line.RoomId, "ROOM_ID_REQUIRED");
            var room = await _repository.GetActiveRoomAsync(roomId, cancellationToken);
            if (room is null || (room.SegmentPrice <= 0 && !(backfill is not null && line.UnitPrice.HasValue)))
                throw new BusinessException("此包廂目前無法訂購。", "ROOM_UNAVAILABLE");

            var startsAt = ToTaiwanDateTime(line.RequestedStartsAt);
            if (backfill is null && startsAt < now)
                throw new BusinessException("包廂開始時間不可早於目前時間。", "ROOM_START_IN_PAST");
            var coveredMinutes = checked(line.SegmentCount * settings.SegmentMinutes);
            var endsAt = backfill is null ? startsAt.AddMinutes(coveredMinutes)
                : BackfillServiceEnd(startsAt, line.ActualEndsAt, backfillPeriod!, now);

            var itemId = NewId();
            var roomPrice = backfill is not null ? line.UnitPrice ?? room.SegmentPrice : room.SegmentPrice;
            var total = checked(roomPrice * line.SegmentCount);
            items.Add(new NewOrderItem(itemId, "room_service", room.Id, null,
                $"{room.RoomName}｜包廂", roomPrice, 1, line.SegmentCount,
                coveredMinutes, total, "per_segment", sort++));
            rooms.Add(new NewOrderRoom(NewId(), itemId, room.Id, room.RoomName,
                session.BusinessDate.Date, startsAt, endsAt, line.SegmentCount,
                settings.SegmentMinutes, roomPrice, total, backfill is null ? "scheduled" : "completed"));
        }

        foreach (var line in request.Tips)
        {
            if (line.DistributionMode is not null)
            {
                if (backfill is null)
                    throw new BusinessException("員工小費分配請由後台補登已成交訂單建立。", "TIP_BACKFILL_REQUIRED");
                var distribution = OrderTipDistributionPolicy.Calculate(line.Amount, line.DistributionMode,
                    line.Allocations, await _finance.GetTipStaffOptionsAsync(session.Id, cancellationToken));
                var tipItemId = NewId();
                var label = distribution.Mode == "public" ? "公共小費（按工時分配）" : distribution.Mode == "custom" ? "小費｜自訂比例" : "小費｜指定店員";
                items.Add(new NewOrderItem(tipItemId, "tip", null, null, label, line.Amount, 1, null, null,
                    line.Amount, "tip_allocation", sort++));
                tips.Add(new NewOrderTip(NewId(), tipItemId, null, label, line.Amount, 100, 0, line.Amount, 0)
                    { Distribution = distribution });
                continue;
            }
            if (line.Allocations.Count > 0)
                throw new BusinessException("請指定小費分配方式。", "TIP_DISTRIBUTION_INVALID");
            string? staffName = null;
            var staffPercentage = line.StaffPercentage;
            if (string.IsNullOrWhiteSpace(line.StaffId))
                staffPercentage = 0;
            else
                staffName = await _repository.GetStaffNameAsync(line.StaffId, cancellationToken)
                    ?? throw new BusinessException("找不到小費指定店員。", "TIP_STAFF_NOT_FOUND");
            var staffAmount = (int)((long)line.Amount * staffPercentage / 100);
            var storeAmount = line.Amount - staffAmount;
            var itemId = NewId();
            items.Add(new NewOrderItem(itemId, "tip", line.StaffId, null,
                staffName is null ? "公共小費（按工時分配）" : storeAmount > 0 ? $"小費｜{staffName}＋公共小費" : $"小費｜{staffName}", line.Amount, 1, null, null,
                line.Amount, "tip_allocation", sort++));
            // The customer contract calls the remainder a staff pool, not company income.
            var standardDistribution = OrderTipDistributionPolicy.FromStandard(line.Amount, line.StaffId, staffName, staffPercentage);
            tips.Add(new NewOrderTip(NewId(), itemId, line.StaffId, staffName, line.Amount,
                staffPercentage, 100 - staffPercentage, staffAmount, storeAmount) { Distribution = standardDistribution });
        }

        var subtotalLong = items.Sum(item => (long)item.LineTotal);
        if (subtotalLong > int.MaxValue)
            throw new BusinessException("訂單總金額超過上限，請分開下單。", "ORDER_TOTAL_TOO_LARGE");
        var subtotal = (int)subtotalLong;
        var creditApplied = Math.Min(session.RemainingMealCredit, mealSubtotal);
        var hasNomination = nominees.Count > 0;
        var initialStatus = backfill is not null ? "completed" : requiresStoreConfirmation || hasNomination ? "submitted" : "confirmed";
        var storeConfirmationStatus = requiresStoreConfirmation ? "pending" : "not_required";
        if (requiresStoreConfirmation) intakeMode = "coordination";
        var aggregate = new NewOrderAggregate(orderId, session.Id, CreateOrderNumber(now), "standard", null,
            initialStatus, intakeMode, storeConfirmationStatus,
            initialStatus == "submitted" ? now : null, now,
            subtotal, creditApplied, subtotal - creditApplied,
            string.IsNullOrWhiteSpace(request.CustomerNote) ? null : request.CustomerNote.Trim(), items, nominees, rooms, tips);
        return aggregate with {
            Backfill = backfill,
            CustomerLocation = string.IsNullOrWhiteSpace(request.CustomerLocation) ? null : request.CustomerLocation.Trim(),
            MenuSnapshotJson = JsonSerializer.Serialize(new MenuOrderSnapshot(menuLines,
            menu.PricingRules.Where(x => x.Policy.ShowOnOrder).Select(x => new MenuRuleSnapshot(x.Id, x.Title, x.Description, x.PriceText, x.Policy)).ToArray(),
            session.PrepaidMealCredit, settings.BaseNominationFee, settings.SegmentMinutes, session.RemainingMealCredit), MenuPolicies.Json) };
    }

    private static DateTime BackfillServiceEnd(DateTime startsAt, DateTimeOffset? endsAt,
        BusinessPeriodRow period, DateTime now)
    {
        if (endsAt is null)
            throw new BusinessException("補登已完成服務請填寫實際結束時間。", "ORDER_BACKFILL_END_REQUIRED");
        var end = endsAt.Value.ToOffset(TimeSpan.FromHours(8)).DateTime;
        OrderBackfillPolicy.ValidateTime(startsAt, period, now);
        OrderBackfillPolicy.ValidateTime(end, period, now);
        if (end <= startsAt)
            throw new BusinessException("實際結束時間必須晚於開始時間。", "ORDER_BACKFILL_END_INVALID");
        return end;
    }

    public async Task<OrderDto> SubmitAddonAsync(string token, SubmitAddonRequest request,
        CancellationToken cancellationToken)
    {
        var session = await ValidateTokenAsync(token, cancellationToken);
        var submission = await ResolveSubmissionAsync(session, cancellationToken);
        var parent = await GetAddonParentAsync(request.ParentNomineeId, cancellationToken);
        if (parent.SessionId != session.Id)
            throw new ForbiddenException("不可替其他顧客的指名追加服務。", "ADDON_SESSION_FORBIDDEN");
        return await CreateAddonAsync(parent, request, "customer", null, null, false,
            submission.IntakeMode, submission.RequiresStoreConfirmation, cancellationToken);
    }

    public async Task<OrderDto> UpdateCustomerOrderAsync(string token, string orderId,
        UpdateCustomerOrderRequest request, CancellationToken cancellationToken)
    {
        var session = await ValidateTokenAsync(token, cancellationToken);
        if (session.SessionStatus != "active")
            throw new BusinessException("顧客離店後不可修改訂單位置或備註。", "ORDER_SESSION_READONLY");
        if (request.CustomerNote is null && request.CustomerLocation is null)
            throw new BusinessException("請至少修改送餐位置或顧客備註。", "ORDER_UPDATE_EMPTY");
        var bundle = await _repository.GetOrderAsync(Required(orderId, "ORDER_ID_REQUIRED"), cancellationToken);
        var order = bundle.Orders.SingleOrDefault()
            ?? throw new BusinessException("找不到訂單。", "ORDER_NOT_FOUND");
        if (order.SessionId != session.Id)
            throw new BusinessException("找不到訂單。", "ORDER_NOT_FOUND");
        await _repository.UpdateOrderAsync(order.Id,
            request.CustomerNote is null ? null : request.CustomerNote.Trim(),
            request.CustomerLocation is null ? null : request.CustomerLocation.Trim(), null,
            session.Id, "customer", _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(order.Id, cancellationToken), cancellationToken)).Single();
    }

    public async Task<IReadOnlyList<OrderDto>> GetMyOrdersAsync(string token, CancellationToken cancellationToken)
    {
        var session = await ValidateTokenAsync(token, cancellationToken);
        return await MapOrdersAsync(await _repository.GetOrdersBySessionAsync(session.Id, cancellationToken), cancellationToken);
    }

    public async Task<OrderingCustomerBillDto> GetCustomerBillAsync(string token, CancellationToken cancellationToken)
    {
        var session = await ValidateTokenAsync(token, cancellationToken);
        return await _finance.GetCustomerBillAsync(session.Id, cancellationToken);
    }

    public async Task<IReadOnlyList<AdminOrderSessionDto>> GetAdminSessionsAsync(DateOnly? businessDate,
        string? search, CancellationToken cancellationToken)
    {
        var day = businessDate ?? (await GetBusinessContextAsync(cancellationToken)).ReferenceBusinessDate;
        return (await _repository.GetAdminSessionsAsync(day, search, cancellationToken)).Select(row =>
            new AdminOrderSessionDto(MapSession(row), row.OrderCount, row.WaitingOrderCount,
                row.ConfirmedOrderCount, row.TotalAmount, ToOffset(row.LastOrderedAt))).ToArray();
    }

    public async Task<IReadOnlyList<OrderDto>> GetAdminOrdersAsync(string sessionId, CancellationToken cancellationToken)
    {
        _ = await GetSessionByIdAsync(sessionId, cancellationToken);
        return await MapOrdersAsync(await _repository.GetOrdersBySessionAsync(sessionId, cancellationToken), cancellationToken);
    }

    public async Task<AdminOrderLookupDto> GetAdminOrderAsync(string orderId, CancellationToken cancellationToken)
    {
        var bundle = await _repository.GetOrderAsync(orderId, cancellationToken);
        var row = bundle.Orders.SingleOrDefault() ?? throw new NotFoundException("訂單不存在。", "ORDER_NOT_FOUND");
        var session = await GetSessionByIdAsync(row.SessionId, cancellationToken);
        return new(MapSession(session), (await MapOrdersAsync(bundle, cancellationToken)).Single());
    }

    public async Task<OrderingSettingsDto> GetSettingsAsync(CancellationToken cancellationToken)
        => MapSettings(await _repository.GetSettingsAsync(cancellationToken));

    public async Task<OrderingBusinessContextDto> GetBusinessContextAsync(CancellationToken cancellationToken)
        => await ResolveBusinessContextAsync(await _repository.GetSettingsAsync(cancellationToken),
            _clock.LocalDateTime, cancellationToken);

    public async Task<OrderingBusinessContextDto> OpenBusinessPeriodAsync(OpenBusinessPeriodRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var now = _clock.LocalDateTime;
        var plan = await _plans.GetAsync(request.BusinessDate, cancellationToken);
        var projectedClose = request.ProjectedCloseAt ?? plan.EndsAt.DateTime;
        if (!plan.IsOpened) ValidateProjectedClose(now, projectedClose);
        var opened = await _repository.GetOrCreateBusinessPeriodAsync(new BusinessPeriodRow
        {
            Id = NewId(), BusinessDate = request.BusinessDate.ToDateTime(TimeOnly.MinValue),
            StartsAt = plan.StartsAt.DateTime, EndsAt = plan.EndsAt.DateTime,
            ActualOpenedAt = now, ProjectedCloseAt = projectedClose, FlowVersion = request.FlowVersion,
            OperationId = request.OperationId,
            PeriodStatus = "open", IntakeMode = "normal", UpdatedAt = now, UpdatedBy = ActorId(actor)
        }, cancellationToken);
        return await MapBusinessPeriodContextAsync(opened, now, cancellationToken);
    }

    public async Task<OrderingBusinessContextDto> ApplyBusinessPeriodActionAsync(
        BusinessPeriodActionRequest request, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var now = _clock.LocalDateTime;
        var period = (request.BusinessDate.HasValue
            ? await _repository.GetBusinessPeriodByDateAsync(request.BusinessDate.Value, cancellationToken)
            : await _repository.GetActiveBusinessPeriodAsync(now, cancellationToken))
            ?? throw new BusinessException("目前沒有可操作的營業日。", "BUSINESS_PERIOD_NOT_FOUND");
        var metrics = await _repository.GetBusinessPeriodMetricsAsync(DateOnly.FromDateTime(period.BusinessDate),
            cancellationToken);
        // State and version checks occur after operation replay under the repository lock.
        if (request.Action == "set_projected_close")
        {
            if (!request.ProjectedCloseAt.HasValue)
                throw new BusinessException("請提供新的預計關店時間。", "PROJECTED_CLOSE_REQUIRED");
            ValidateProjectedClose(period.ActualOpenedAt ?? now, request.ProjectedCloseAt.Value);
            if (metrics.LatestCommittedBusyUntil is { } latest && request.ProjectedCloseAt.Value < latest)
                throw new BusinessException($"已有成立服務至 {latest:MM/dd HH:mm}，預計關店時間不可早於該時間。",
                    "PROJECTED_CLOSE_BEFORE_COMMITTED_SERVICE");
        }
        if (request.Action == "set_intake_mode" &&
            request.IntakeMode is not ("normal" or "coordination" or "staff_only"))
            throw new BusinessException("接單模式無效。", "INTAKE_MODE_INVALID");
        if (request.Action == "close" && metrics.UnfinishedOrderCount > 0)
            throw new BusinessException($"目前仍有 {metrics.UnfinishedOrderCount} 張未完成訂單；請先切換僅店員接單並完成處理。",
                "BUSINESS_PERIOD_HAS_UNFINISHED_ORDERS");
        if (request.Action == "settle" && metrics.UnfinishedOrderCount > 0)
            throw new BusinessException("仍有未完成訂單，不能完成結算。", "BUSINESS_PERIOD_HAS_UNFINISHED_ORDERS");

        await _repository.ApplyBusinessPeriodActionAsync(period.Id, request.Action,
            request.ProjectedCloseAt, request.IntakeMode,
            string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
            ActorId(actor), ActorRole(actor), now, cancellationToken, request.ExpectedVersion, request.OperationId);
        return await MapBusinessPeriodContextAsync((await _repository.GetBusinessPeriodByDateAsync(DateOnly.FromDateTime(period.BusinessDate), cancellationToken))!, now, cancellationToken);
    }

    public async Task<OrderingBusinessDayOverrideDto?> GetBusinessDayOverrideAsync(
        CancellationToken cancellationToken)
    {
        var row = await _repository.GetBusinessDayOverrideAsync(cancellationToken);
        if (row is null)
            return null;

        var mapped = MapBusinessDayOverride(row)!;
        return row.Enabled && row.ExpiresAt > _clock.LocalDateTime
            ? mapped
            : mapped with { Enabled = false };
    }

    public async Task<OrderingBusinessDayOverrideDto> SaveBusinessDayOverrideAsync(
        UpdateOrderingBusinessDayOverrideRequest request, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        var startsAt = DateTime.SpecifyKind(request.StartsAt, DateTimeKind.Unspecified);
        var endsAt = DateTime.SpecifyKind(request.EndsAt, DateTimeKind.Unspecified);
        if (request.BusinessDate != DateOnly.FromDateTime(startsAt))
            throw new BusinessException("測試營業日必須與測試開始時間的日期相同。", "BUSINESS_DAY_OVERRIDE_DATE_INVALID");
        if (endsAt <= startsAt || endsAt - startsAt > TimeSpan.FromDays(1))
            throw new BusinessException("測試營業時間必須大於 0 且不可超過 24 小時。", "BUSINESS_DAY_OVERRIDE_WINDOW_INVALID");
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (reason is null)
            throw new BusinessException("啟用正式環境測試營業日必須填寫測試原因。", "BUSINESS_DAY_OVERRIDE_REASON_REQUIRED");
        var now = _clock.LocalDateTime;
        var expiresAt = now.AddMinutes(Math.Clamp(request.DurationMinutes, 1, 1440));
        var row = new BusinessDayOverrideRow
        {
            Id = "default",
            BusinessDate = request.BusinessDate.ToDateTime(TimeOnly.MinValue),
            StartsAt = startsAt,
            EndsAt = endsAt,
            ExpiresAt = expiresAt,
            Enabled = true,
            Reason = reason,
            UpdatedBy = ActorId(actor),
            UpdatedAt = now
        };
        await _repository.SaveBusinessDayOverrideAsync(row, ActorId(actor), ActorRole(actor), now, cancellationToken);
        return MapBusinessDayOverride(row)!;
    }

    public async Task DisableBusinessDayOverrideAsync(ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        await _repository.DisableBusinessDayOverrideAsync(ActorId(actor), ActorRole(actor),
            _clock.LocalDateTime, cancellationToken);
    }

    public async Task<OrderingSettingsDto> SaveSettingsAsync(UpdateOrderingSettingsRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var tipPresetAmounts = NormalizeTipPresetAmounts(request.TipPresetAmounts);
        if (!(request.ReminderAfterMinutes < request.EscalateAfterMinutes &&
              request.EscalateAfterMinutes < request.ExpireAfterMinutes))
            throw new BusinessException("提醒時間必須早於升級時間，升級時間必須早於失效時間。", "ORDER_TIMEOUT_SEQUENCE_INVALID");
        ValidateBusinessHours(request.BusinessDayStartMinute, request.BusinessDayEndMinute,
            request.BusinessDayEndsNextDay);
        var row = new OrderingSettingsRow
        {
            MinimumMealCredit = request.MinimumMealCredit,
            BaseNominationFee = request.BaseNominationFee,
            TipPresetAmount1 = tipPresetAmounts[0],
            TipPresetAmount2 = tipPresetAmounts[1],
            TipPresetAmount3 = tipPresetAmounts[2],
            TipPresetAmount4 = tipPresetAmounts[3],
            SegmentMinutes = request.SegmentMinutes,
            ReminderAfterMinutes = request.ReminderAfterMinutes,
            EscalateAfterMinutes = request.EscalateAfterMinutes,
            ExpireAfterMinutes = request.ExpireAfterMinutes,
            BusinessDayStartMinute = request.BusinessDayStartMinute,
            BusinessDayEndMinute = request.BusinessDayEndMinute,
            BusinessDayEndsNextDay = request.BusinessDayEndsNextDay
        };
        await _repository.SaveSettingsAsync(row, ActorId(actor), _clock.LocalDateTime, cancellationToken);
        return await GetSettingsAsync(cancellationToken);
    }

    public async Task<OrderingSettingsDto> PauseNominationAsync(PauseNominationRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var until = request.Minutes == 0 ? (DateTime?)null : _clock.LocalDateTime.AddMinutes(request.Minutes);
        await _repository.SetNominationPauseAsync(until, ActorId(actor), _clock.LocalDateTime, cancellationToken);
        return await GetSettingsAsync(cancellationToken);
    }

    public async Task<OrderDto> ConfirmNomineeAsync(string orderId, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        var role = ActorRole(actor);
        var privileged = role is AdminRole.Manager or AdminRole.Developer;
        var staffId = actor.FindFirstValue(AdminAuthConstants.StaffMemberIdClaimType)
            ?? (privileged ? null : throw new ForbiddenException("此帳號尚未連結店員，無法確認指名。", "STAFF_ACCOUNT_NOT_LINKED"));
        await _repository.ConfirmNomineeAsync(orderId, staffId, ActorId(actor), privileged,
            _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public async Task<OrderDto> RescheduleOrderAsync(string orderId, RescheduleOrderRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var startsAt = ToTaiwanDateTime(request.RequestedStartsAt);
        if (startsAt < _clock.LocalDateTime)
            throw new BusinessException("重新排程時間不可早於目前時間。", "NOMINATION_START_IN_PAST");
        await _repository.RescheduleOrderAsync(orderId, startsAt, ActorId(actor), ActorRole(actor),
            _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public async Task<OrderDto> DecideStoreConfirmationAsync(string orderId, StoreOrderDecisionRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        await _repository.DecideStoreConfirmationAsync(orderId, request.Decision,
            string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
            ActorId(actor), ActorRole(actor), _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public async Task<OrderDto> BackfillServedOrderAsync(string orderId, BackfillServedOrderRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var status = Required(request.Status, "BACKFILL_STATUS_REQUIRED");
        var reason = Required(request.Reason, "BACKFILL_REASON_REQUIRED");
        var now = _clock.LocalDateTime;
        if (request.ActualStartsAt == default)
            throw new BusinessException("補登已接待必須填寫實際開始時間。", "BACKFILL_START_REQUIRED");
        var actualStartsAt = ToTaiwanDateTime(request.ActualStartsAt);
        var actualEndsAt = request.ActualEndsAt.HasValue ? ToTaiwanDateTime(request.ActualEndsAt.Value) : (DateTime?)null;

        if (actualStartsAt > now)
            throw new BusinessException("實際開始時間不可晚於目前時間。", "BACKFILL_START_IN_FUTURE");
        if (status == "completed")
        {
            if (!actualEndsAt.HasValue)
                throw new BusinessException("補登已完成必須填寫實際結束時間。", "BACKFILL_END_REQUIRED");
            if (actualEndsAt.Value < actualStartsAt)
                throw new BusinessException("實際結束時間不可早於開始時間。", "BACKFILL_TIME_RANGE_INVALID");
            if (actualEndsAt.Value > now)
                throw new BusinessException("已完成服務的實際結束時間不可晚於目前時間。", "BACKFILL_END_IN_FUTURE");
        }
        else if (actualEndsAt.HasValue)
        {
            throw new BusinessException("補登服務中不需要填寫實際結束時間。", "BACKFILL_END_NOT_ALLOWED");
        }

        await _repository.BackfillServedOrderAsync(orderId, status, actualStartsAt, actualEndsAt, reason,
            ActorId(actor), ActorRole(actor), actor.FindFirstValue(AdminAuthConstants.StaffMemberIdClaimType),
            now, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public async Task<OrderDto> UpdateOrderAsync(string orderId, UpdateAdminOrderRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.Status))
            throw new BusinessException("不可直接指定訂單狀態，請使用合法的狀態操作。", "ORDER_STATUS_DIRECT_UPDATE_FORBIDDEN");
        await _repository.UpdateOrderAsync(orderId, request.CustomerNote, request.CustomerLocation, request.InternalNote,
            ActorId(actor), ActorRole(actor), _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public async Task<IReadOnlyList<StaffServiceDto>> GetAddonOptionsAsync(string nomineeId,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var parent = await GetAddonParentAsync(nomineeId, cancellationToken);
        EnsureAddonActor(parent, actor);
        EnsureAddonParentActive(parent);
        return (await _staffService.GetStaffServicesAsync(parent.StaffId, cancellationToken,
                DateOnly.FromDateTime(parent.BusinessDate)))
            .Where(item => item.IsNominatable && item.Price.HasValue).ToArray();
    }

    public async Task<OrderDto> SubmitAdminAddonAsync(string nomineeId, SubmitAddonRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var parent = await GetAddonParentAsync(nomineeId, cancellationToken);
        EnsureAddonActor(parent, actor);
        var normalized = new SubmitAddonRequest
        {
            ParentNomineeId = nomineeId,
            ServiceId = request.ServiceId,
            SegmentCount = request.SegmentCount,
            ParticipantCount = request.ParticipantCount
        };
        return await CreateAddonAsync(parent, normalized, "staff", ActorId(actor), ActorRole(actor), true,
            "staff_only", false, cancellationToken);
    }

    public async Task<OrderDto> ConfirmAddonAsync(string orderId, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        var staffId = actor.FindFirstValue(AdminAuthConstants.StaffMemberIdClaimType);
        var data = await _repository.GetFulfillmentAsync(orderId, cancellationToken);
        if (data.FlowVersion >= 2)
        {
            var unit = data.Units.Single(u => u.Kind == "addon");
            await TransitionFulfillmentAsync(orderId, unit.Id, new FulfillmentTransitionRequest {
                OperationId = Guid.NewGuid().ToString(), ExpectedVersion = unit.Version, Action = "accept"
            }, actor, cancellationToken);
        }
        else await _repository.ConfirmAddonAsync(orderId, staffId, ActorId(actor), ActorRole(actor), _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public async Task<OrderDto> ShortenNominationAsync(string orderId, string nomineeId,
        ShortenNominationRequest request, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var reason = Required(request.Reason, "NOMINATION_SHORTEN_REASON_REQUIRED");
        await _repository.ShortenNominationAsync(orderId,
            Required(nomineeId, "ORDER_NOMINEE_ID_REQUIRED"), request.SegmentCount, reason,
            ActorId(actor), ActorRole(actor), _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public async Task<OrderDto> TransitionOrderAsync(string orderId, OrderTransitionRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var action = Required(request.Action, "ORDER_TRANSITION_ACTION_REQUIRED");
        if (action is "cancel" or "reject" or "return_to_reschedule" && string.IsNullOrWhiteSpace(request.Reason))
            throw new BusinessException("取消、退回或要求重新排程時必須填寫原因。", "ORDER_TRANSITION_REASON_REQUIRED");
        var bundle = await _repository.GetOrderAsync(orderId, cancellationToken);
        if (action is "start" or "complete" && bundle.Nominees.Any(n => n.OrderId == orderId))
        {
            var eligibility = await GetOrderServiceEligibilityAsync(orderId, actor, cancellationToken);
            await ExecuteOrderServiceAsync(orderId, new OrderServiceCommandRequest {
                OperationId = Guid.NewGuid().ToString(), Snapshot = eligibility.Snapshot,
                Action = action == "start" ? "start_now" : "complete", Reason = request.Reason
            }, actor, cancellationToken);
            return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
        }
        await _repository.TransitionOrderAsync(orderId, action,
            string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
            ActorId(actor), ActorRole(actor), _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public async Task<OrderDto> UpdateOrderItemAsync(string orderId, string itemId, UpdateOrderItemRequest request,
        ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        await _repository.UpdateOrderItemAsync(orderId, itemId, request.Name, request.UnitPrice, request.Quantity,
            ActorId(actor), ActorRole(actor), _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public async Task<OrderDto> DeleteOrderItemAsync(string orderId, string itemId, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        await _repository.DeleteOrderItemAsync(orderId, itemId, ActorId(actor), ActorRole(actor),
            _clock.LocalDateTime, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    public Task CancelOrderAsync(string orderId, OrderActionRequest request, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
        => _repository.CancelPendingOrderAsync(orderId, request.Reason, ActorId(actor), ActorRole(actor),
            _clock.LocalDateTime, cancellationToken);

    public async Task<IReadOnlyList<OrderingReportSummaryDto>> GetReportAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        if (to < from || to.DayNumber - from.DayNumber > 366)
            throw new BusinessException("報表日期範圍無效或超過 366 天。", "REPORT_RANGE_INVALID");
        return (await _repository.GetReportAsync(from, to, cancellationToken)).Select(row =>
            new OrderingReportSummaryDto(row.BusinessDate, row.OrderCount, row.GrossAmount,
                row.MealCreditApplied, row.NetAmount, row.StaffTipAmount, row.StoreTipAmount)).ToArray();
    }

    public async Task<int> ExpireWaitingOrdersAsync(CancellationToken cancellationToken)
    {
        var settings = await _repository.GetSettingsAsync(cancellationToken);
        await _repository.EnterCoordinationAtProjectedCloseAsync(_clock.LocalDateTime, cancellationToken);
        return await _repository.ExpireWaitingOrdersAsync(_clock.LocalDateTime.AddMinutes(-settings.ExpireAfterMinutes),
            _clock.LocalDateTime, cancellationToken);
    }

    public async Task<int> RunExpiryMaintenanceAsync(ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        if (ActorRole(actor) is not (AdminRole.Manager or AdminRole.Developer))
            throw new ForbiddenException("只有店經理或開發者可以執行等待單逾時處理。", "ORDER_EXPIRY_SCOPE_FORBIDDEN");
        return await ExpireWaitingOrdersAsync(cancellationToken);
    }

    private async Task<OrderSessionRow> ValidateTokenAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new BusinessException("缺少點餐碼。", "ORDER_TOKEN_REQUIRED");
        var normalized = token.Trim();
        OrderSessionRow session;
        try
        {
            var payload = _tokens.Read(normalized);
            session = await _repository.GetSessionByTokenHashAsync(_tokens.Hash(normalized), cancellationToken)
                ?? throw new BusinessException("點餐碼已失效或已重新補發。", "ORDER_TOKEN_REVOKED");
            if (!string.Equals(session.Id, payload.SessionId, StringComparison.Ordinal) ||
                !string.Equals(session.GameId, payload.GameId, StringComparison.Ordinal) ||
                payload.BusinessDate != DateOnly.FromDateTime(session.BusinessDate))
                throw new BusinessException("點餐碼資料不一致。", "ORDER_TOKEN_MISMATCH");
        }
        catch (BusinessException exception) when (exception.ErrorCode == "ORDER_TOKEN_INVALID")
        {
            session = await _repository.GetSessionByShortCodeHashAsync(_tokens.Hash(normalized), cancellationToken)
                ?? throw new BusinessException("點餐碼已失效或已重新補發。", "ORDER_TOKEN_REVOKED");
        }
        EnsureAccessible(session);
        return session;
    }

    private async Task<OrderSessionRow> GetSessionByIdAsync(string sessionId, CancellationToken cancellationToken)
        => await _repository.GetSessionByIdAsync(Required(sessionId, "ORDER_SESSION_ID_REQUIRED"), cancellationToken)
            ?? throw new BusinessException("找不到顧客點餐資料。", "ORDER_SESSION_NOT_FOUND");

    private static void EnsureAccessible(OrderSessionRow session)
    {
        if (session.SessionStatus is not ("active" or "readonly"))
            throw new BusinessException("此點餐碼已停用。", "ORDER_SESSION_INACTIVE");
    }

    private async Task<IReadOnlyList<OrderDto>> MapOrdersAsync(OrderBundle bundle, CancellationToken cancellationToken, bool includeFulfillment = true)
    {
        var settings = await _repository.GetSettingsAsync(cancellationToken);
        var now = _clock.LocalDateTime;
        var fulfillment = new Dictionary<string, IReadOnlyList<FulfillmentUnitDto>>();
        foreach (var row in bundle.Orders.Where(o => includeFulfillment && o.FlowVersion >= 2))
            fulfillment[row.Id] = (await _repository.GetFulfillmentAsync(row.Id, cancellationToken)).Units;
        return bundle.Orders.Select(order =>
        {
            var queueMinutes = order.QueueEnteredAt.HasValue
                ? Math.Max(0, (int)Math.Floor((now - order.QueueEnteredAt.Value).TotalMinutes)) : 0;
            var stage = order.StoreConfirmationStatus == "pending"
                ? "等待店員接受協調單"
                : QueueStage(order.OrderStatus, queueMinutes, settings);
            return new OrderDto(order.Id, order.OrderNumber, order.OrderKind, order.ParentNomineeId,
                order.OrderStatus, order.IntakeModeSnapshot, order.StoreConfirmationStatus, stage, queueMinutes,
                ToOffset(order.SubmittedAt)!.Value, ToOffset(order.ConfirmedAt), ToOffset(order.StartedAt),
                ToOffset(order.CompletedAt), order.Subtotal,
                order.MealCreditApplied, order.TotalAmount, order.CustomerNote, order.InternalNote,
                bundle.Items.Where(item => item.OrderId == order.Id).OrderBy(item => item.SortOrder).Select(item =>
                    new OrderItemDto(item.Id, item.ItemType, item.ReferenceId, item.ParentItemId,
                        item.NameSnapshot, item.UnitPrice, item.Quantity, item.SegmentCount,
                        item.DurationMinutes, item.LineTotal, item.PriceRule)
                    {
                        IsChampagneTower = item.IsChampagneTower,
                        RecipientStaffId = item.RecipientStaffId, RecipientStaffName = item.RecipientStaffName
                    }).ToArray(),
                bundle.Nominees.Where(item => item.OrderId == order.Id)
                    .Select(item => MapNominee(item, bundle)).ToArray(),
                bundle.Tips.Where(item => item.OrderId == order.Id).Select(item =>
                    new OrderTipDto(item.Id, item.StaffId, item.StaffNameSnapshot, item.TipAmount,
                        item.StaffPercentage, item.StorePercentage, item.StaffAmount, item.StoreAmount)).ToArray(),
                bundle.Addons.Where(item => item.OrderId == order.Id).Select(item =>
                    new OrderAddonDto(item.Id, item.ParentNomineeId, item.StaffId, item.StaffNameSnapshot,
                        item.ServiceId, item.ServiceNameSnapshot, item.SegmentCount, item.ServiceDurationMinutes,
                        item.ParticipantCount, item.AddonStatus, ToOffset(item.ConfirmedAt))).ToArray(),
                bundle.History.Where(item => item.OrderId == order.Id).Select(item =>
                    new OrderStatusHistoryDto(item.FromStatus ?? string.Empty, item.ToStatus, item.Reason,
                        item.ActorType, ToOffset(item.CreatedAt)!.Value)).ToArray(),
                bundle.RoomBookings.Where(item => item.OrderId == order.Id).Select(item =>
                    new OrderRoomBookingDto(item.Id, item.RoomId, item.RoomNameSnapshot,
                        item.SegmentCount, item.SegmentMinutesSnapshot, item.UnitPrice, item.TotalAmount,
                        ToOffset(item.StartsAt)!.Value, ToOffset(item.EndsAt)!.Value, item.OrderStatus)).ToArray()) {
                            SessionId = order.SessionId, CustomerLocation = order.CustomerLocation,
                            Backfill = order.BackfillJson is null ? null : JsonSerializer.Deserialize<OrderBackfillDto>(order.BackfillJson),
                            BusinessPeriodId = order.BusinessPeriodId, FlowVersion = order.FlowVersion,
                            Fulfillment = fulfillment.GetValueOrDefault(order.Id) ?? [],
                            MenuSnapshot = order.MenuSnapshotJson is null ? null : JsonSerializer.Deserialize<JsonElement>(order.MenuSnapshotJson)
                        };
        }).ToArray();
    }

    private static OrderNomineeDto MapNominee(OrderNomineeRow item, OrderBundle bundle)
    {
        var serviceItem = bundle.Items.FirstOrDefault(row => row.OrderId == item.OrderId &&
            row.ItemType == "staff_service" && row.ReferenceId == item.ServiceId);
        var segmentMinutes = Math.Max(1, item.SegmentMinutesSnapshot);
        var minimumSegments = serviceItem?.PriceRule == "fixed_duration"
            ? (int)Math.Ceiling(item.ServiceDurationMinutes / (double)segmentMinutes)
            : 1;
        return new OrderNomineeDto(item.Id, item.StaffId, item.StaffNameSnapshot, item.ServiceId,
            item.ServiceNameSnapshot, item.NominationMode, item.SegmentCount, item.ServiceDurationMinutes,
            segmentMinutes, minimumSegments, item.ReservedMinutes, item.BufferMinutesSnapshot,
            ToOffset(item.RequestedStartsAt)!.Value, ToOffset(item.RequestedServiceEndsAt)!.Value,
            ToOffset(item.RequestedBusyUntil)!.Value, item.ConfirmationStatus, ToOffset(item.ConfirmedAt));
    }

    private async Task<AddonParentRow> GetAddonParentAsync(string nomineeId, CancellationToken cancellationToken)
        => await _repository.GetAddonParentAsync(Required(nomineeId, "ADDON_PARENT_REQUIRED"), cancellationToken)
            ?? throw new BusinessException("找不到原指名時段。", "ADDON_PARENT_NOT_FOUND");

    private void EnsureAddonParentActive(AddonParentRow parent)
    {
        if (parent.ParentOrderStatus is not ("confirmed" or "in_service" or "partially_confirmed") ||
            parent.ServiceEndsAt <= _clock.LocalDateTime)
            throw new BusinessException("只有已成立且尚未結束的指名時段可以追加服務。", "ADDON_PARENT_INACTIVE");
    }

    private static void EnsureAddonActor(AddonParentRow parent, ClaimsPrincipal actor)
    {
        var role = ActorRole(actor);
        var staffId = actor.FindFirstValue(AdminAuthConstants.StaffMemberIdClaimType);
        if (staffId != parent.StaffId && role is not ("manager" or "developer"))
            throw new ForbiddenException("只有被指名店員本人、店經理或開發者可以代客追加服務。", "ADDON_SCOPE_FORBIDDEN");
    }

    private async Task<OrderDto> CreateAddonAsync(AddonParentRow parent, SubmitAddonRequest request,
        string actorType, string? actorId, string? actorRole, bool confirmImmediately,
        string intakeMode, bool requiresStoreConfirmation,
        CancellationToken cancellationToken)
    {
        EnsureAddonParentActive(parent);
        var now = _clock.LocalDateTime;
        var offer = await _repository.GetStaffOfferAsync(parent.StaffId,
            Required(request.ServiceId, "ADDON_SERVICE_REQUIRED"), DateOnly.FromDateTime(parent.BusinessDate),
            cancellationToken);
        if (offer is null || !offer.StaffIsNominatable || !offer.ServiceIsEnabled || !offer.Price.HasValue)
            throw new BusinessException("此服務目前無法加購。", "ADDON_SERVICE_UNAVAILABLE");

        var effectiveStart = parent.StartsAt > now ? parent.StartsAt : now;
        var remainingMinutes = Math.Max(0, (int)Math.Floor((parent.ServiceEndsAt - effectiveStart).TotalMinutes));
        var segmentMinutes = Math.Max(1, parent.SegmentMinutes);
        var requestedDuration = offer.DurationMinutes is > 0
            ? offer.DurationMinutes.Value
            : checked(request.SegmentCount * segmentMinutes);
        var minimumSegments = (int)Math.Ceiling(requestedDuration / (double)segmentMinutes);
        if (request.SegmentCount < minimumSegments)
            throw new BusinessException($"此加購服務至少需要 {minimumSegments} 節。", "ADDON_SEGMENTS_INSUFFICIENT");
        if (requestedDuration > remainingMinutes)
            throw new BusinessException($"原指名目前只剩 {remainingMinutes} 分鐘，無法放入 {requestedDuration} 分鐘的服務；請另開新指名訂單。",
                "ADDON_EXCEEDS_REMAINING_TIME");

        var unitPrice = checked(offer.Price.Value + Math.Max(0, request.ParticipantCount - 1) *
            (offer.AdditionalPersonPrice ?? 0));
        var quantity = offer.DurationMinutes is > 0 ? 1 : request.SegmentCount;
        var total = checked(unitPrice * quantity);
        var orderId = NewId();
        var status = confirmImmediately ? "confirmed" : "submitted";
        var storeConfirmationStatus = requiresStoreConfirmation ? "pending" : "not_required";
        var item = new NewOrderItem(NewId(), "staff_service_addon", offer.ServiceId, null,
            $"{parent.StaffName}｜加購 {offer.ServiceName}", unitPrice, quantity, request.SegmentCount,
            requestedDuration, total, offer.DurationMinutes is > 0 ? "fixed_duration" : "per_segment", 0);
        var aggregate = new NewAddonAggregate(orderId, parent.SessionId, CreateOrderNumber(now), parent.NomineeId,
            status, intakeMode, storeConfirmationStatus, confirmImmediately ? null : now, now, total, item,
            NewId(), parent.StaffId, parent.StaffName,
            offer.ServiceId, offer.ServiceName, request.SegmentCount, requestedDuration, request.ParticipantCount,
            confirmImmediately ? "confirmed" : "waiting", actorType, actorId, actorRole);
        await _repository.CreateAddonOrderAsync(aggregate, cancellationToken);
        return (await MapOrdersAsync(await _repository.GetOrderAsync(orderId, cancellationToken), cancellationToken)).Single();
    }

    private static string QueueStage(string status, int minutes, OrderingSettingsRow settings)
        => status switch
        {
            "needs_reschedule" => "需重新排程",
            "expired" => "已失效",
            "confirmed" => "已成立",
            "in_service" => "服務中",
            "completed" => "已完成",
            "cancelled" => "已取消",
            "rejected" => "已退回",
            _ when minutes >= settings.ExpireAfterMinutes => "逾時",
            _ when minutes >= settings.EscalateAfterMinutes => "升級",
            _ when minutes >= settings.ReminderAfterMinutes => "提醒",
            _ => "等待確認"
        };

    private OrderingSettingsDto MapSettings(OrderingSettingsRow row)
        => new(row.MinimumMealCredit, row.BaseNominationFee, TipPresetAmounts(row), row.SegmentMinutes,
            row.ReminderAfterMinutes, row.EscalateAfterMinutes, row.ExpireAfterMinutes,
            row.BusinessDayStartMinute, row.BusinessDayEndMinute, row.BusinessDayEndsNextDay,
            ToOffset(row.NominationPausedUntil), row.NominationPausedUntil > _clock.LocalDateTime);

    private static IReadOnlyList<int> TipPresetAmounts(OrderingSettingsRow row)
        => [
            row.TipPresetAmount1 > 0 ? row.TipPresetAmount1 : DefaultTipPresetAmounts[0],
            row.TipPresetAmount2 > 0 ? row.TipPresetAmount2 : DefaultTipPresetAmounts[1],
            row.TipPresetAmount3 > 0 ? row.TipPresetAmount3 : DefaultTipPresetAmounts[2],
            row.TipPresetAmount4 > 0 ? row.TipPresetAmount4 : DefaultTipPresetAmounts[3]
        ];

    private static int[] NormalizeTipPresetAmounts(IReadOnlyList<int>? values)
    {
        if (values is null || values.Count != 4 || values.Any(value => value is < 1 or > 1_000_000) ||
            values.Distinct().Count() != 4)
            throw new BusinessException("小費預設金額必須是四個不重複、介於 1 至 1,000,000 Gil 的整數。", "TIP_PRESETS_INVALID");
        return values.ToArray();
    }

    private async Task<OrderingBusinessContextDto> ResolveBusinessContextAsync(OrderingSettingsRow settings,
        DateTime now, CancellationToken cancellationToken)
    {
        var overrideRow = await _repository.GetActiveBusinessDayOverrideAsync(now, cancellationToken);
        if (overrideRow is not null)
        {
            var overrideDate = DateOnly.FromDateTime(overrideRow.BusinessDate);
            return new OrderingBusinessContextDto(overrideDate, overrideDate,
                ClientContentMappings.ToTaiwanOffset(overrideRow.StartsAt),
                ClientContentMappings.ToTaiwanOffset(overrideRow.EndsAt), true, true,
                ClientContentMappings.ToTaiwanOffset(overrideRow.ExpiresAt), "open", "normal",
                ClientContentMappings.ToTaiwanOffset(overrideRow.StartsAt),
                ClientContentMappings.ToTaiwanOffset(overrideRow.EndsAt), null, null,
                true, false, false);
        }
        ValidateBusinessHours(settings.BusinessDayStartMinute, settings.BusinessDayEndMinute,
            settings.BusinessDayEndsNextDay);
        var dayContext = await _businessDay.GetCurrentAsync(cancellationToken);
        var persisted = await _repository.GetBusinessPeriodByDateAsync(dayContext.BusinessDate, cancellationToken);
        if (persisted is not null)
            return await MapBusinessPeriodContextAsync(persisted, now, cancellationToken);

        return new OrderingBusinessContextDto(null, dayContext.BusinessDate,
            ClientContentMappings.ToTaiwanOffset(dayContext.StartsAt),
            ClientContentMappings.ToTaiwanOffset(dayContext.EndsAt), false);

    }

    private async Task<OrderingBusinessContextDto> ResolveSessionBusinessContextAsync(OrderSessionRow session,
        CancellationToken cancellationToken)
    {
        var now = _clock.LocalDateTime;
        var settings = await _repository.GetSettingsAsync(cancellationToken);
        var overrideRow = await _repository.GetActiveBusinessDayOverrideAsync(now, cancellationToken);
        if (overrideRow is not null && DateOnly.FromDateTime(overrideRow.BusinessDate) ==
            DateOnly.FromDateTime(session.BusinessDate))
            return await ResolveBusinessContextAsync(settings, now, cancellationToken);
        var period = await _repository.GetBusinessPeriodByDateAsync(DateOnly.FromDateTime(session.BusinessDate),
            cancellationToken);
        if (period is not null)
            return await MapBusinessPeriodContextAsync(period, now, cancellationToken);
        var scheduled = WindowFor(DateOnly.FromDateTime(session.BusinessDate), settings);
        return new OrderingBusinessContextDto(null, scheduled.BusinessDate,
            ClientContentMappings.ToTaiwanOffset(scheduled.StartsAt),
            ClientContentMappings.ToTaiwanOffset(scheduled.EndsAt), false);
    }

    private async Task<SubmissionContext> ResolveSubmissionAsync(OrderSessionRow session,
        CancellationToken cancellationToken, bool allowStaffAssist = false)
    {
        if (session.SessionStatus != "active")
            throw new BusinessException("此點餐碼目前只能查看訂單；如需加點請洽店員重新開放。",
                "ORDER_SESSION_READONLY");
        var context = await ResolveSessionBusinessContextAsync(session, cancellationToken);
        if (context.IsTestOverride && context.CurrentBusinessDate == DateOnly.FromDateTime(session.BusinessDate))
            return new SubmissionContext(context, "normal", false);
        if (context.PeriodStatus != "open")
        {
            if (allowStaffAssist && context.PeriodStatus == "settled")
                throw new BusinessException("本時段已正式結算；請使用「補登已成交訂單」登記遺漏內容。", "ORDER_BACKFILL_REQUIRED");
            // A closed but not yet settled period still needs a staff-only path
            // for missed orders found after the doors are closed.  Customers
            // and already settled periods remain read-only.
            if (!allowStaffAssist || context.PeriodStatus != "closed")
                throw new BusinessException("目前已停止顧客新增訂單；已選內容會保留，請洽店員協助。",
                    "ORDERING_STAFF_ASSIST_REQUIRED");
            return new SubmissionContext(context, "staff_only", false);
        }
        var intakeMode = context.PastProjectedClose && context.IntakeMode == "normal"
            ? "coordination" : context.IntakeMode;
        if (intakeMode == "staff_only" && !allowStaffAssist)
            throw new BusinessException("目前改由店員協助送單；已選內容會保留。",
                "ORDERING_STAFF_ASSIST_REQUIRED");
        return new SubmissionContext(context, intakeMode, intakeMode == "coordination");
    }

    private async Task<OrderingBusinessContextDto> MapBusinessPeriodContextAsync(BusinessPeriodRow period,
        DateTime now, CancellationToken cancellationToken)
    {
        var businessDate = DateOnly.FromDateTime(period.BusinessDate);
        var metrics = await _repository.GetBusinessPeriodMetricsAsync(businessDate, cancellationToken);
        var isOpen = period.PeriodStatus == "open";
        var projectedClose = period.ProjectedCloseAt ?? period.EndsAt;
        var pastProjectedClose = isOpen && now >= projectedClose;
        var intakeMode = pastProjectedClose && period.IntakeMode == "normal"
            ? "coordination" : period.IntakeMode;
        var canCustomerSubmit = isOpen && (intakeMode is "normal" or "coordination");
        return new OrderingBusinessContextDto(isOpen ? businessDate : null, businessDate,
            ClientContentMappings.ToTaiwanOffset(period.StartsAt),
            ClientContentMappings.ToTaiwanOffset(period.EndsAt), isOpen, false, null,
            period.PeriodStatus, intakeMode, ToOffset(period.ActualOpenedAt),
            ToOffset(projectedClose), ToOffset(period.ActualClosedAt), ToOffset(period.SettledAt),
            canCustomerSubmit, intakeMode == "coordination", pastProjectedClose,
            metrics.OpenSessionCount, metrics.WaitingOrderCount, metrics.UnfinishedOrderCount,
            ToOffset(metrics.LatestCommittedBusyUntil)) { BusinessPeriodId=period.Id, FlowVersion=period.FlowVersion, Version=period.Version };
    }

    private static BusinessWindow WindowFor(DateOnly businessDate, OrderingSettingsRow settings)
    {
        var startsAt = businessDate.ToDateTime(TimeOnly.MinValue).AddMinutes(settings.BusinessDayStartMinute);
        var endDate = settings.BusinessDayEndsNextDay ? businessDate.AddDays(1) : businessDate;
        var endsAt = endDate.ToDateTime(TimeOnly.MinValue).AddMinutes(settings.BusinessDayEndMinute);
        return new BusinessWindow(businessDate, startsAt, endsAt);
    }

    private static void ValidateBusinessHours(int startsAtMinute, int endsAtMinute, bool endsNextDay)
    {
        if (startsAtMinute is < 0 or > 1439 || endsAtMinute is < 0 or > 1439)
            throw new BusinessException("營業時間必須介於 00:00 至 23:59。", "BUSINESS_HOURS_INVALID");
        if (!endsNextDay && endsAtMinute <= startsAtMinute)
            throw new BusinessException("同日結束時間必須晚於開始時間。", "BUSINESS_HOURS_INVALID");
        if (endsNextDay && endsAtMinute > startsAtMinute)
            throw new BusinessException("勾選隔日結束時，結束時間不可晚於開始時間；最長營業區段為 24 小時。", "BUSINESS_HOURS_INVALID");
    }

    private static void ValidateProjectedClose(DateTime actualOpenedAt, DateTime projectedCloseAt)
    {
        if (projectedCloseAt <= actualOpenedAt)
            throw new BusinessException("預計關店時間必須晚於實際開店時間。", "PROJECTED_CLOSE_INVALID");
        if (projectedCloseAt > actualOpenedAt.AddHours(48))
            throw new BusinessException("單一營業期最長為 48 小時；如需更長請重新確認營業日。", "PROJECTED_CLOSE_TOO_LATE");
    }

    private sealed record BusinessWindow(DateOnly BusinessDate, DateTime StartsAt, DateTime EndsAt);
    private sealed record SubmissionContext(OrderingBusinessContextDto Context, string IntakeMode,
        bool RequiresStoreConfirmation);

    private static OrderSessionDto MapSession(OrderSessionRow row)
        => new(row.Id, row.GameId, row.CustomerName, DateOnly.FromDateTime(row.BusinessDate),
            row.MaxNominatedStaff, row.PrepaidMealCredit, row.RemainingMealCredit, row.SessionStatus) { BusinessPeriodId=row.BusinessPeriodId, FlowVersion=row.FlowVersion, EntryStatus=row.EntryStatus, DepartedAt=ToOffset(row.DepartedAt) };

    private static OrderingBusinessDayOverrideDto? MapBusinessDayOverride(BusinessDayOverrideRow? row)
        => row is null ? null : new OrderingBusinessDayOverrideDto(row.Enabled,
            DateOnly.FromDateTime(row.BusinessDate), ClientContentMappings.ToTaiwanOffset(row.StartsAt),
            ClientContentMappings.ToTaiwanOffset(row.EndsAt), ClientContentMappings.ToTaiwanOffset(row.ExpiresAt),
            row.Reason, row.UpdatedBy, ClientContentMappings.ToTaiwanOffset(row.UpdatedAt));

    private OrderSessionIssuedDto Issued(OrderSessionRow row, string token, string shortCode, string recoveryCode)
        => new(MapSession(row), token, _tokens.BuildOrderUrl(shortCode), recoveryCode);

    private static string ActorId(ClaimsPrincipal actor)
        => actor.FindFirstValue(AdminAuthConstants.UserIdClaimType)
            ?? actor.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new UnauthorizedException();

    private static string ActorRole(ClaimsPrincipal actor)
        => actor.FindFirstValue(AdminAuthConstants.RoleClaimType) ?? "unknown";

    private static DateTime ToTaiwanDateTime(DateTimeOffset value)
        => value.ToOffset(TaiwanOffset).DateTime;

    private static DateTimeOffset? ToOffset(DateTime? value)
        => value.HasValue ? ClientContentMappings.ToTaiwanOffset(value.Value) : null;

    private static string Required(string? value, string code)
        => string.IsNullOrWhiteSpace(value) ? throw new BusinessException("必要欄位未填。", code) : value.Trim();

    private static string NewId() => Guid.NewGuid().ToString("D");

    private static string CreateOrderNumber(DateTime now)
        => $"{now:yyyyMMdd-HHmmss}-{RandomNumberGenerator.GetInt32(1000, 10000)}";
}
