using System.Net;
using System.Net.Http.Json;
using TaskMarket.Api.Controllers;
using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Identity.Queries;

namespace TaskMarket.Api.IntegrationTests.Identity;

/// <summary>GET /api/accounts/me (D-067).</summary>
[Collection(ApiCollection.Name)]
public sealed class MyAccountTests(TaskMarketApiFactory factory)
{
    [Fact]
    public async Task Customer_without_a_profile_gets_their_details_and_no_profile_status()
    {
        var (client, email) = await RegisterAndLoginAsync("me");

        var me = await GetMeAsync(client);

        me.Email.ShouldBe(email);
        me.FirstName.ShouldBe("Test");
        me.LastName.ShouldBe("Customer");
        me.PhoneNumber.ShouldBe("+1 555 0100");
        me.Roles.ShouldBe(["Customer"]);
        me.ContractorProfileStatus.ShouldBeNull();
    }

    [Fact]
    public async Task Response_follows_UpdateMyAccount()
    {
        var (client, _) = await RegisterAndLoginAsync("me-update");
        (await client.PutAsJsonAsync("/api/accounts/me", new UpdateMyAccountRequest("Maya", "Stone", "+1 555 0777")))
            .EnsureSuccessStatusCode();

        var me = await GetMeAsync(client);

        me.FirstName.ShouldBe("Maya");
        me.LastName.ShouldBe("Stone");
        me.PhoneNumber.ShouldBe("+1 555 0777");
    }

    [Fact]
    public async Task Profile_status_and_roles_follow_the_contractor_flow_without_a_new_token()
    {
        var (client, _) = await RegisterAndLoginAsync("me-contractor");
        var submit = await client.PostAsJsonAsync("/api/contractor-profiles",
            new SubmitContractorProfileRequest("Rita", "+1 555 0101", null, "Springfield", [1], TaskMarketApiFactory.TestDocuments));
        submit.EnsureSuccessStatusCode();
        var profileId = (await submit.Content.ReadFromJsonAsync<SubmitContractorProfileResponse>())!.ContractorProfileId;

        var submitted = await GetMeAsync(client);
        submitted.ContractorProfileStatus.ShouldBe("Submitted");
        submitted.Roles.ShouldBe(["Customer"]);

        var admin = factory.CreateHttpsClient();
        await factory.LoginAsync(admin, TaskMarketApiFactory.AdminEmail, TaskMarketApiFactory.AdminPassword);
        (await admin.PostAsync($"/api/admin/contractor-profiles/{profileId}/verify", null)).EnsureSuccessStatusCode();
        await factory.DrainOutboxAsync();

        var active = await GetMeAsync(client); // same access token as before activation
        active.ContractorProfileStatus.ShouldBe("Active");
        active.Roles.ShouldBe(["Contractor", "Customer"]);
    }

    [Fact]
    public async Task Seeded_admin_has_no_phone_and_anonymous_callers_are_refused()
    {
        var admin = factory.CreateHttpsClient();
        await factory.LoginAsync(admin, TaskMarketApiFactory.AdminEmail, TaskMarketApiFactory.AdminPassword);

        var me = await GetMeAsync(admin);

        me.Email.ShouldBe(TaskMarketApiFactory.AdminEmail);
        me.PhoneNumber.ShouldBeNull();
        me.Roles.ShouldBe(["Admin"]);
        (await factory.CreateHttpsClient().GetAsync("/api/accounts/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task<(HttpClient Client, string Email)> RegisterAndLoginAsync(string prefix)
    {
        var client = factory.CreateHttpsClient();
        var email = TaskMarketApiFactory.NewEmail(prefix);
        await factory.RegisterAndConfirmAsync(client, email);
        await factory.LoginAsync(client, email);
        return (client, email);
    }

    private static async Task<MyAccountDto> GetMeAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MyAccountDto>("/api/accounts/me"))!;
}
