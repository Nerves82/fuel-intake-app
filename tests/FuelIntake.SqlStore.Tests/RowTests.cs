using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore.Tests;

public class RowTests
{
    [Fact]
    public void Split_keeps_ssns_out_of_the_json_and_encrypts_them()
    {
        var rows = IntakeRows.Split(Fake.Family(), Fake.Ssns());

        Assert.DoesNotContain("000123456", rows.AnswersJson);
        Assert.DoesNotContain("654", rows.AnswersJson);
        Assert.Equal(3, rows.Members.Count);
        Assert.Equal("3456", rows.Members[0].SsnLast4);
        Assert.Equal("4321", rows.Members[1].SsnLast4);
        Assert.Null(rows.Members[2].SsnCipher);
        Assert.DoesNotContain("000123456"u8.ToArray(), rows.Members.Select(m => m.SsnCipher));
    }

    [Fact]
    public void Split_fills_member_1_from_the_client_and_copies_searchable_columns()
    {
        var rows = IntakeRows.Split(Fake.Family(), Fake.Ssns());

        Assert.Equal(("Testy", "Sampleton", new DateOnly(1980, 11, 17)), (rows.Members[0].FirstName, rows.Members[0].LastName, rows.Members[0].DateOfBirth));
        Assert.Equal("Demo", rows.Members[1].FirstName);
        Assert.Equal("Sampleton", rows.Client.LastName);
        Assert.Equal("05819", rows.Client.Zip);
        Assert.Equal("TEST-0001", rows.CaseNumber);
        Assert.True(rows.Client.IsTestData);
    }

    [Fact]
    public void Join_gives_back_the_same_record()
    {
        var original = Fake.Family();
        var rows = IntakeRows.Split(original, Fake.Ssns());

        var back = IntakeRows.Join(rows.AnswersJson, rows.Members, Fake.Ssns());

        Assert.Equal(IntakeJson.Serialize(original), IntakeJson.Serialize(back));
    }

    [Fact]
    public void Split_leaves_the_callers_record_alone()
    {
        var record = Fake.Family();
        IntakeRows.Split(record, Fake.Ssns());
        Assert.Equal("000123456", record.Household[0].Ssn);
    }

    [Fact]
    public void Ssn_encryption_round_trips_and_differs_every_time()
    {
        var p = Fake.Ssns();
        var a = p.Protect("000123456");
        var b = p.Protect("000123456");
        Assert.NotEqual(a, b);
        Assert.Equal("000123456", p.Unprotect(a));
    }

    [Fact]
    public void Ssn_from_another_key_or_tampered_is_refused()
    {
        var cipher = Fake.Ssns().Protect("000123456");
        var other = new AesGcmSsnProtector(new byte[32]);
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => other.Unprotect(cipher));
        cipher[^1] ^= 1;
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => Fake.Ssns().Unprotect(cipher));
    }

    [Fact]
    public void Ssn_key_must_be_32_bytes() =>
        Assert.Throws<ArgumentException>(() => new AesGcmSsnProtector(new byte[16]));

    [Theory]
    [InlineData("_TEST Sampleton, Testy", true)]
    [InlineData("Sampleton, Testy", false)]
    [InlineData("_PENDING 20261201-0900 ab12", false)]
    public void Only_test_folders_use_the_database(string folder, bool expected) =>
        Assert.Equal(expected, DevDataGuard.UsesDatabase(folder));

    [Fact]
    public void Guard_refuses_a_record_not_marked_as_test_data()
    {
        var r = Fake.Family();
        r.IsTestData = false;
        Assert.NotNull(DevDataGuard.Problem("_TEST Sampleton, Testy", r));
    }

    [Fact]
    public void Guard_refuses_an_ssn_that_could_be_real()
    {
        var r = Fake.Family();
        r.Household[1].Ssn = "123-45-6789";
        Assert.Contains("000", DevDataGuard.Problem("_TEST Sampleton, Testy", r));
    }

    [Fact]
    public void Guard_accepts_fake_test_data() =>
        Assert.Null(DevDataGuard.Problem("_TEST Sampleton, Testy", Fake.Family()));

    [Theory]
    [InlineData(@"C:\Users\x\Documents\Client Files\_TEST Sampleton, Testy", "_TEST Sampleton, Testy")]
    [InlineData(@"C:\Clients\_TEST Sampleton, Testy\", "_TEST Sampleton, Testy")]
    [InlineData("/tmp/clients/_TEST A, B", "_TEST A, B")]
    [InlineData("_TEST A, B", "_TEST A, B")]
    public void Folder_name_from_client_id(string id, string expected) =>
        Assert.Equal(expected, SqlClientStore.FolderNameOf(id));

    [Fact]
    public void Settings_need_the_dev_database()
    {
        var ok = SqlExperimentSettings.Parse("""{ "connectionString": "Server=x", "ssnKey": "AAAA", "database": "dev" }""");
        Assert.Equal("Server=x", ok.ConnectionString);
        Assert.Throws<InvalidOperationException>(() => SqlExperimentSettings.Parse("""{ "connectionString": "Server=x", "ssnKey": "AAAA", "database": "PROD" }"""));
        Assert.Throws<InvalidOperationException>(() => SqlExperimentSettings.Parse("""{ "ssnKey": "AAAA" }"""));
    }

    [Fact]
    public void Settings_file_may_have_comments()
    {
        var s = SqlExperimentSettings.Parse("""
            {
              // a note for whoever opens the file
              "connectionString": "Server=tcp:example.database.windows.net,1433;Authentication=Active Directory Interactive;",
              "ssnKey": "AAAA",
              "database": "DEV",
              "applySchema": true
            }
            """);
        Assert.True(s.ApplySchema);
        Assert.Contains("Interactive", s.ConnectionString);
    }

    [Fact]
    public void Settings_ssn_key_is_checked()
    {
        var good = SqlExperimentSettings.Parse($$"""{ "connectionString": "Server=x", "ssnKey": "{{AesGcmSsnProtector.NewKey()}}" }""");
        Assert.NotNull(good.SsnProtector());
        var bad = SqlExperimentSettings.Parse("""{ "connectionString": "Server=x", "ssnKey": "not base64!" }""");
        Assert.Throws<InvalidOperationException>(() => bad.SsnProtector());
    }

    [Fact]
    public void Schema_scripts_are_numbered_and_split_on_go()
    {
        Assert.Equal(1, SqlSchema.Scripts[0].Version);
        var batches = SqlSchema.Batches("CREATE SCHEMA crm;\nGO\nCREATE TABLE crm.T (x int);\n  go  \n").ToList();
        Assert.Equal(["CREATE SCHEMA crm;", "CREATE TABLE crm.T (x int);"], batches);
    }
}
