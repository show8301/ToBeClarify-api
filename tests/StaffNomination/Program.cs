using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using ToBeClarify.Api.Models.Entities;
using ToBeClarify.Api.Models.Media;
using ToBeClarify.Api.Repositories.Client.Staff;
using ToBeClarify.Api.Services.Client.Staff;
using ToBeClarify.Api.Services.Media;

var date = new DateOnly(2026, 12, 16);
var repository = new StaffFixture();
var staff = new StaffService(repository, new MediaUrlService(Options.Create(new MediaOptions()), new HttpContextAccessor()));
foreach (var enabled in new[] { false, true })
{
    repository.Member.IsNominatable = enabled;
    var item = (await staff.GetStaffAsync(null, default, date)).Single();
    var detail = await staff.GetStaffDetailAsync("member", default);
    var services = await staff.GetStaffServicesAsync("member", default, date);
    if (repository.LookupDate != date) throw new Exception("The parent business date was lost.");
    if (item.IsNominatable != enabled || detail.IsNominatable != enabled)
        throw new Exception("Staff flag mismatch.");
    var all = item.CommonServices.Concat(item.SpecialServices)
        .Concat(detail.CommonServices).Concat(detail.SpecialServices).Concat(services).ToArray();
    if (all.Length != 6 || all.Any(x => x.IsNominatable != enabled))
        throw new Exception("Service flag diverged from staff eligibility.");
}
Console.WriteLine("Staff list, detail and service flags agree for enabled and disabled staff.");

sealed class StaffFixture : IStaffRepository
{
    public StaffRow Member { get; } = new() { Id = "member" };
    public DateOnly? LookupDate { get; private set; }
    private readonly StaffServiceRow[] services =
    [
        new() { Id = "a", StaffId = "member", ServiceType = "common" },
        new() { Id = "b", StaffId = "member", ServiceType = "special" }
    ];

    public Task<IReadOnlyList<StaffRow>> GetStaffMembersAsync(int? limit, CancellationToken ct, DateOnly? businessDate = null)
        => Task.FromResult<IReadOnlyList<StaffRow>>([Member]);

    public Task<StaffRow?> GetStaffMemberAsync(string id, CancellationToken ct, DateOnly? businessDate = null)
    {
        LookupDate = businessDate;
        return Task.FromResult<StaffRow?>(Member);
    }

    public Task<IReadOnlyList<StaffServiceRow>> GetStaffServicesAsync(string id, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<StaffServiceRow>>(services);

    public Task<IReadOnlyList<StaffServiceRow>> GetStaffServicesAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<StaffServiceRow>>(services);

    public Task<IReadOnlyList<StaffGalleryItemRow>> GetStaffGalleryItemsAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<StaffGalleryItemRow>>([]);
}
