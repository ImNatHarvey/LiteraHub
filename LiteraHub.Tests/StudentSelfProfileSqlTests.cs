using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Settings;
using LiteraHub.Data.Bootstrap;
using LiteraHub.Data.Repositories;
using LiteraHub.Services.Security;
using LiteraHub.Services.Students;
using Microsoft.Data.SqlClient;
using Xunit;
using Xunit.Abstractions;

namespace LiteraHub.Tests;

public sealed class StudentSelfProfileSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task PersonalInformationIsValidatedOwnedImmutableIdentityAndAudited()
    {
        string database = "LiteraHub_F84_Profile_" + Guid.NewGuid().ToString("N");
        output.WriteLine("Isolated student-profile database: " + database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions
        {
            Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!, Name = database
        }, hasher, (_, _) => true);
        bool passed = false;
        try
        {
            Assert.Contains(28, boot.AppliedVersions);
            var factory = new Factory(boot.ConnectionString);
            await using (var db = factory.CreateConnection())
            {
                await db.OpenAsync();
                int role = await db.QuerySingleAsync<int>("SELECT RoleId FROM dbo.Roles WHERE Name=N'Borrower' AND IsSystem=1;");
                async Task<(int id, int user, SessionContext session)> Account(string number, string username)
                {
                    int id = await db.QuerySingleAsync<int>("""
                        INSERT dbo.Students(StudentNo,FirstName,LastName,HouseNo,Street,Municipality,CityProvince,ZipCode,BirthDate,Gender,MobileNo,Email)
                        OUTPUT INSERTED.StudentId VALUES(@number,N'Original',N'Fixture',N'1',N'Test Street',N'Fixture Town',N'Fixture Province',N'3000','2004-01-01',N'Male',N'09170000000',N'fixture@example.invalid');
                        """, new { number });
                    int user = await db.QuerySingleAsync<int>("""
                        INSERT dbo.Users(Username,PasswordHash,RoleId,StudentId,MustChangePassword,IsActive)
                        OUTPUT INSERTED.UserId VALUES(@username,@hash,@role,@id,0,1);
                        """, new { username, hash=hasher.Hash("FixturePassword123"), role, id });
                    long version = await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@user;", new { user });
                    var session = new SessionContext(); session.SignIn(new UserSession(user,username,"Borrower",id){SessionVersion=version});
                    return (id,user,session);
                }
                var a = await Account("STU-800000001","fixture.profile.a");
                var b = await Account("STU-800000002","fixture.profile.b");
                var portal = new StudentPortalRepository(factory,a.session);
                var otherPortal = new StudentPortalRepository(factory,b.session);
                var original = Assert.IsType<Student>(await portal.GetOwnDetailsAsync());
                var other = Assert.IsType<Student>(await otherPortal.GetOwnDetailsAsync());
                Assert.Equal(a.id,original.StudentId); Assert.Equal(b.id,other.StudentId);
                var service = new StudentSelfService(portal,original);
                var input = new StudentInput(original.StudentNo,"Updated",null,"Fixture","2","New Street",original.Municipality,original.CityProvince,"3000",new DateTime(2004,2,1),"Other","09171111111",null,"updated@example.invalid");
                Assert.Null(await service.GetByIdAsync(b.id));
                Assert.False((await service.UpdateAsync(b.id,input)).Success);
                Assert.False((await service.UpdateAsync(a.id,input with {StudentNo=other.StudentNo})).Success);
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>portal.UpdateOwnDetailsAsync(other,input with {StudentNo=other.StudentNo}));
                Assert.False((await service.UpdateAsync(a.id,input with {Email="invalid email"})).Success);
                Assert.False((await service.UpdateAsync(a.id,input with {BirthDate=DateTime.Today.AddDays(1)})).Success);
                Assert.False((await service.CreateAsync(input)).Success);
                Assert.False((await service.DeleteAsync(a.id)).Success);
                Assert.False((await service.SetActiveAsync(a.id,false)).Success);
                // Convert the old address using actual embedded PSGC hierarchy.
                var catalog = PsgcCatalog.Instance;
                var region = catalog.Regions.First(r=>catalog.Provinces(r.Code).Any(p=>catalog.Localities(r.Code,p.Code).Any(l=>catalog.Barangays(l.Code).Any())));
                var province = catalog.Provinces(region.Code).First(p=>catalog.Localities(region.Code,p.Code).Any(l=>catalog.Barangays(l.Code).Any()));
                var locality = catalog.Localities(region.Code,province.Code).First(l=>catalog.Barangays(l.Code).Any());
                var barangay = catalog.Barangays(locality.Code).First();
                input = input with {RegionCode=region.Code,ProvinceCode=province.Code,CityMunicipalityCode=locality.Code,BarangayCode=barangay.Code};
                Assert.False((await service.UpdateAsync(a.id,input with {BarangayCode="0000000000"})).Success);
                var saved = await service.UpdateAsync(a.id,input);
                Assert.True(saved.Success,saved.Error);
                var updated = Assert.IsType<Student>(await portal.GetOwnDetailsAsync());
                Assert.Equal("Updated",updated.FirstName); Assert.Equal("updated@example.invalid",updated.Email);
                Assert.Equal(original.StudentNo,updated.StudentNo); Assert.Equal(barangay.Code,updated.BarangayCode);
                Assert.Equal(locality.Name,updated.Municipality); Assert.Equal(province.Name,updated.CityProvince);
                Assert.Equal("Original",(await otherPortal.GetOwnDetailsAsync())!.FirstName);
                Assert.Equal("fixture.profile.a",await db.QuerySingleAsync<string>("SELECT Username FROM dbo.Users WHERE UserId=@user;",new {user=a.user}));
                Assert.Equal(1,await db.QuerySingleAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE ActorUserId=@user AND EntityId=@id AND Module=N'Students' AND Action=N'Updated' AND Outcome=N'Success';",new {user=a.user,id=a.id}));
                // The original editor snapshot is now stale; a second save must not overwrite it.
                Assert.False((await service.UpdateAsync(a.id,input with {FirstName="Stale"})).Success);
                var fresh = new StudentSelfService(portal,updated);
                await db.ExecuteAsync("UPDATE dbo.Users SET SessionVersion=SessionVersion+1 WHERE UserId=@user;",new {user=a.user});
                Assert.Null(await portal.GetOwnDetailsAsync());
                Assert.False((await fresh.UpdateAsync(a.id,input with {FirstName="Denied"})).Success);
                long currentVersion=await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@user;",new {user=a.user});
                a.session.SignIn(new UserSession(a.user,"fixture.profile.a","Borrower",a.id){SessionVersion=currentVersion});
                Assert.Equal("Updated",(await portal.GetOwnDetailsAsync())!.FirstName);
                await db.ExecuteAsync("UPDATE dbo.Students SET IsActive=0 WHERE StudentId=@id;",new {id=a.id});
                Assert.Null(await portal.GetOwnDetailsAsync());
                Assert.False((await fresh.UpdateAsync(a.id,input)).Success);
            }
            passed=true;
        }
        finally
        {
            // Preserve a failed fixture for diagnosis; delete only this successful isolated test database.
            if(passed)
            {
                using var pooled=new SqlConnection(boot.ConnectionString); SqlConnection.ClearPool(pooled);
                await using var master=new SqlConnection(new SqlConnectionStringBuilder(boot.ConnectionString){InitialCatalog="master"}.ConnectionString);
                await master.OpenAsync(); await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
            }
        }
    }
}
