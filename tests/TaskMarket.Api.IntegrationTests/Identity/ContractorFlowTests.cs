using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Common.Paging;
using TaskMarket.Application.Identity.Queries;

namespace TaskMarket.Api.IntegrationTests.Identity;

/// <summary>Phase 1 "Done when": a contractor can submit a profile, be verified by Admin and become available.</summary>
[Collection(ApiCollection.Name)]
public sealed class ContractorFlowTests(TaskMarketApiFactory factory)
{
    [Fact]
    public async Task Contractor_submits_profile_admin_verifies_and_P2_activates_contractor()
    {
        var contractor = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("contractor");
        await factory.RegisterAndConfirmAsync(contractor, email);
        await factory.LoginAsync(contractor, email);

        // 0.5 SubmitContractorProfile
        var submit = await contractor.PostAsJsonAsync("/api/contractor-profiles",
            new SubmitContractorProfileRequest("Bob Builder", "+1 555 0100", "Plumbing and tiling", "Springfield", [1], TaskMarketApiFactory.TestDocuments));
        submit.StatusCode.ShouldBe(HttpStatusCode.Created);
        var profileId = (await submit.Content.ReadFromJsonAsync<SubmitContractorProfileResponse>())!.ContractorProfileId;

        // A non-admin cannot verify
        (await contractor.PostAsync($"/api/admin/contractor-profiles/{profileId}/verify", null))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Admin sees it in "profiles awaiting verification"
        var admin = factory.CreateHttpsClient();
        await factory.LoginAsync(admin, TaskMarketApiFactory.AdminEmail, TaskMarketApiFactory.AdminPassword);
        var awaiting = await admin.GetFromJsonAsync<PagedResult<ContractorProfileDto>>(
            "/api/admin/contractor-profiles/awaiting-verification?page=1&pageSize=100");
        awaiting!.Items.ShouldContain(p => p.Id == profileId && p.Email == email);

        // 0.6 VerifyContractorIdentity
        (await admin.PostAsync($"/api/admin/contractor-profiles/{profileId}/verify", null))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await contractor.GetFromJsonAsync<ContractorProfileDto>("/api/contractor-profiles/me"))!
            .Status.ShouldBe("Verified");

        // P2 (from the outbox) -> 0.8 ActivateContractor
        await factory.DrainOutboxAsync();
        var mine = (await contractor.GetFromJsonAsync<ContractorProfileDto>("/api/contractor-profiles/me"))!;
        mine.Status.ShouldBe("Active");
        mine.IsAvailableForMatching.ShouldBeTrue();

        // After refresh the access token carries the Contractor role
        var refresh = await contractor.PostAsync("/api/auth/refresh", null);
        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        var token = (await refresh.Content.ReadFromJsonAsync<AccessTokenResponse>())!.AccessToken;
        ReadRoles(token).ShouldBe(["Customer", "Contractor"], ignoreOrder: true);

        var activated = await factory.WithDbAsync(db => db.OutboxMessages
            .CountAsync(m => m.EventName == "ContractorActivated" && m.Content.Contains(profileId.ToString())));
        activated.ShouldBe(1);
    }

    [Fact]
    public async Task Rejected_contractor_can_resubmit_and_verify_twice_returns_409()
    {
        var contractor = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail("rejected");
        await factory.RegisterAndConfirmAsync(contractor, email);
        await factory.LoginAsync(contractor, email);
        var submit = await contractor.PostAsJsonAsync("/api/contractor-profiles",
            new SubmitContractorProfileRequest("Rita", "+1 555 0101", null, "Springfield", [1], TaskMarketApiFactory.TestDocuments));
        var profileId = (await submit.Content.ReadFromJsonAsync<SubmitContractorProfileResponse>())!.ContractorProfileId;

        var admin = factory.CreateHttpsClient();
        await factory.LoginAsync(admin, TaskMarketApiFactory.AdminEmail, TaskMarketApiFactory.AdminPassword);

        // 0.7 RejectContractorIdentity (reason required)
        (await admin.PostAsJsonAsync($"/api/admin/contractor-profiles/{profileId}/reject", new RejectContractorIdentityRequest("")))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync($"/api/admin/contractor-profiles/{profileId}/reject", new RejectContractorIdentityRequest("Blurry ID")))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var rejected = (await contractor.GetFromJsonAsync<ContractorProfileDto>("/api/contractor-profiles/me"))!;
        rejected.Status.ShouldBe("Rejected");
        rejected.RejectionReason.ShouldBe("Blurry ID");

        // Submitting while Rejected = resubmission; same profile back to Submitted
        var resubmit = await contractor.PostAsJsonAsync("/api/contractor-profiles",
            new SubmitContractorProfileRequest("Rita", "+1 555 0102", "Clear ID attached", "Springfield", [1], TaskMarketApiFactory.TestDocuments));
        resubmit.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await resubmit.Content.ReadFromJsonAsync<SubmitContractorProfileResponse>())!.ContractorProfileId.ShouldBe(profileId);

        // Submitting again while Submitted is refused
        (await contractor.PostAsJsonAsync("/api/contractor-profiles", new SubmitContractorProfileRequest("Rita", "+1 555 0102", null, "Springfield", [1], TaskMarketApiFactory.TestDocuments)))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await admin.PostAsync($"/api/admin/contractor-profiles/{profileId}/verify", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.PostAsync($"/api/admin/contractor-profiles/{profileId}/verify", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsync($"/api/admin/contractor-profiles/{Guid.NewGuid()}/verify", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Anonymous_caller_cannot_submit_profile()
    {
        var client = factory.CreateHttpsClient();

        var response = await client.PostAsJsonAsync("/api/contractor-profiles", new SubmitContractorProfileRequest("X", "1", null, "Springfield", [1], TaskMarketApiFactory.TestDocuments));

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static string[] ReadRoles(string jwt)
    {
        var payload = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
        var role = doc.RootElement.GetProperty("role");
        return role.ValueKind == JsonValueKind.Array
            ? role.EnumerateArray().Select(r => r.GetString()!).ToArray()
            : [role.GetString()!];
    }
}
