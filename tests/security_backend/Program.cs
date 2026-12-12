using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

if (args.Length == 2 && args[0] == "--backup-fixture")
{
    var folder = Path.GetFullPath(args[1]);
    Directory.CreateDirectory(folder);
    var database = Path.Combine(folder, "dotnet-fixture.sqlite");
    if (File.Exists(database) || Directory.Exists(Path.Combine(folder, "backups")))
        throw new IOException("The fixture requires a new destination.");
    var fixtureStore = new QuoteStore(database);
    var fixtureQuote = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"contracts","example-quote.json")))!.AsObject();
    for (var index = 0; index < 4; index++)
    {
        var quote = fixtureQuote.DeepClone().AsObject();
        quote["event"] = $"Synthetic backup interoperability {index}";
        fixtureStore.Save("synthetic-fixture-owner", quote);
    }
    var created = new QuoteBackup(database).CreateIfDue(DateTimeOffset.UtcNow);
    if (!created) throw new InvalidOperationException("Fixture backup was not created.");
    SqliteConnection.ClearAllPools();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        status = "ok",
        source = database,
        snapshot = Directory.GetFiles(Path.Combine(folder,"backups"), "cotiza-*.sqlite").Single()
    }));
    return;
}

var assertions=0;
void Check(bool condition,string label) { if(!condition)throw new Exception(label);assertions++; }
IConfiguration Config(Dictionary<string,string?>? patch=null) {
    var data=new Dictionary<string,string?>{{"OIDC_ISSUER","https://identity.example.test"},{"OIDC_AUDIENCE","cotizasweet"},{"INTEGRATION_SERVICE_KEY",new string('x',48)},{"RUC_SERVICE_URL","http://127.0.0.1:8201"}};
    if(patch!=null)foreach(var entry in patch)data[entry.Key]=entry.Value;
    return new ConfigurationBuilder().AddInMemoryCollection(data).Build();
}
BackendSecurity.ValidateStartup(Config(),new TestEnvironment());assertions++;
foreach(var mediaType in new[]{"application/json","Application/JSON; charset=\"UTF-8\""})Check(BackendSecurity.IsUtf8JsonContentType(mediaType),"Valid UTF-8 JSON rejected");
foreach(var mediaType in new[]{"application/jsonp","text/plain","application/problem+json","application/json; charset=latin1","application/json; charset=\"UTF-16\"","application/json; charset=utf8"})Check(!BackendSecurity.IsUtf8JsonContentType(mediaType),"Unsupported JSON media type/charset accepted");
foreach(var patch in new Dictionary<string,string?>[]{
    new(){{"OIDC_ISSUER","http://127.0.0.1:9200"}},
    new(){{"OIDC_ISSUER","https://user:secret@identity.example.test"}},
    new(){{"OIDC_ISSUER","https://identity.example.test?q=secret"}},
    new(){{"OIDC_AUDIENCE"," "}},
    new(){{"INTEGRATION_SERVICE_KEY","short"}},
    new(){{"INTEGRATION_SERVICE_KEY",new string('é',48)}},
    new(){{"INTEGRATION_SERVICE_KEY",new string('x',47)+" "}},
    new(){{"OIDC_ALLOW_LOCAL_HTTP","true"}}
}){
    var rejected=false;try{BackendSecurity.ValidateStartup(Config(patch),new TestEnvironment());}catch(InvalidOperationException){rejected=true;}
    Check(rejected,"Unsafe production configuration accepted");
}
BackendSecurity.ValidateStartup(Config(new(){{"OIDC_ISSUER","http://127.0.0.1:9200"},{"OIDC_ALLOW_LOCAL_HTTP","true"}}),new TestEnvironment{EnvironmentName="Development"});assertions++;
Check(!OidcProvider.Validate(Config(),new TestEnvironment()),"Standard OIDC profile changed");
Check(OidcProvider.Validate(Config(new(){{"OIDC_PROVIDER","google"},{"OIDC_ISSUER","https://accounts.google.com"},{"OIDC_AUDIENCE","123456-test.apps.googleusercontent.com"}}),new TestEnvironment()),"Google web profile rejected");
foreach(var patch in new Dictionary<string,string?>[]{
    new(){{"OIDC_PROVIDER","other"}},
    new(){{"OIDC_PROVIDER","google"}},
    new(){{"OIDC_PROVIDER","google"},{"OIDC_ISSUER","https://accounts.google.com"},{"OIDC_AUDIENCE","another-audience"}},
}){
    var rejected=false;try{OidcProvider.Validate(Config(patch),new TestEnvironment());}catch(InvalidOperationException){rejected=true;}
    Check(rejected,"Unsafe identity provider accepted");
}
foreach(var verified in new[]{"false","","TRUE"}){
    var user=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("email_verified",verified)}));
    Check(OidcProvider.VerifiedGoogleIdentity(user,"client")== (verified=="TRUE"),"Google email verification ignored");
}
Check(!OidcProvider.VerifiedGoogleIdentity(new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("email_verified","true"),new Claim("azp","other")})),"client"),"Google authorized party ignored");
var multipleGoogleAudiences = new[]
{
    new Claim("email_verified","true"), new Claim("aud","client"), new Claim("aud","another-recipient")
};
Check(!OidcProvider.VerifiedGoogleIdentity(new ClaimsPrincipal(new ClaimsIdentity(multipleGoogleAudiences)),"client"),
      "Google token with multiple audiences and no authorized party was accepted");
Check(OidcProvider.VerifiedGoogleIdentity(new ClaimsPrincipal(new ClaimsIdentity(
          multipleGoogleAudiences.Append(new Claim("azp","client")))),"client"),
      "Google token with multiple audiences and matching authorized party was rejected");

foreach(var address in new[]{"http://external.example.test","ftp://localhost","https://user:secret@internal.example.test","https://internal.example.test/?token=secret","http://api-python.railway.internal.evil.example","http://evil.railway.internal","http://api-python.railway.internal/path","http://api-python.railway.internal:0"}){
    var rejected=false;try{_ = new RucClient(new HttpClient(),Config(new(){{"RUC_SERVICE_URL",address}}));}catch(InvalidOperationException){rejected=true;}
    Check(rejected,"Unsafe service URL accepted");
}
_ = new RucClient(new HttpClient(),Config(new(){{"RUC_SERVICE_URL","http://api-python.railway.internal:8000"}}));assertions++;
var client=new RucClient(new HttpClient(),Config());
Check(client.Authorized(new string('x',48)),"Matching key rejected");
Check(!client.Authorized(null)&&!client.Authorized("bad")&&!client.Authorized(new string('é',48)),"Invalid key accepted");
foreach(var sample in new[]{
    (200,"[]"),(200,"{\"ruc\":123,\"legalName\":[]}"),(200,"not json"),(200,new string('x',16385)),(500,"{\"error\":\"private-example\"}"),(404,"{\"error\":\"private-example\"}"),(429,"{\"error\":\"private-example\"}")
}){
    using var http=new HttpClient(new StaticHandler(sample.Item1,sample.Item2));
    var service=new RucClient(http,Config());
    try{await service.Lookup("20999999990");throw new Exception("Malformed upstream response accepted");}
    catch(RucException error){Check(!error.Message.Contains("private-example")&&error.Status==(sample.Item1==404?404:sample.Item1==429?429:503),"Unsafe upstream error");}
}
// An unavailable source keeps a declared name; wrong or unknown identities stay rejected.
foreach(var sample in new[]{(503,"{}",0),(429,"{}",0),(404,"{}",404),(200,"{\"ruc\":\"20999999990\",\"legalName\":\"Otro nombre\"}",400)}){
    using var http=new HttpClient(new StaticHandler(sample.Item1,sample.Item2));
    var quote=JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"contracts","example-quote.json")))!.AsObject();
    quote["clientType"]="empresa";quote["documentType"]="ruc";quote["clientDocument"]="20999999990";quote["client"]="Escrita a mano";
    quote["clientLookup"]=JsonNode.Parse("{\"source\":\"Decolecta / SUNAT\"}");
    var status=0;try{await new RucClient(http,Config()).Verify(quote);}catch(RucException error){status=error.Status;}
    Check(status==sample.Item3,"Unexpected company identity decision");
    if(status==0){
        Check(quote["clientLookup"]!["source"]!.GetValue<string>()==RucClient.DeclaredSource && quote["client"]!.GetValue<string>()=="Escrita a mano","Forged or verified identity stored for an unavailable source");
        QuoteDomain.Validate(JsonNode.Parse(quote.ToJsonString()));assertions++;
    }
}
{
    using var http=new HttpClient(new StaticHandler(503,"{}"));using var gone=new CancellationTokenSource();gone.Cancel();
    var quote=JsonNode.Parse("{\"clientType\":\"empresa\",\"documentType\":\"ruc\",\"clientDocument\":\"20999999990\",\"client\":\"X\"}")!.AsObject();
    var cancelled=false;try{await new RucClient(http,Config()).Verify(quote,gone.Token);}catch(OperationCanceledException){cancelled=true;}
    Check(cancelled && quote["clientLookup"]==null,"Disconnected caller was saved as unavailable source");
}
foreach(var mutate in new Action<JsonObject>[] {
    q=>q["unexpectedField"]="x",
    q=>q["items"]![0]!["unexpectedField"]="x",
    q=>q["materials"]![0]!["unexpectedField"]="x",
    q=>q["materials"]![0]!["configuration"]!["unexpectedField"]="x",
    q=>q["clientLookup"]!["unexpectedField"]="x"
}){
    var quote=JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"contracts","example-quote.json")))!.AsObject();
    quote["clientLookup"]=JsonNode.Parse("{\"ruc\":\"20999999990\",\"legalName\":\"Synthetic identity\",\"status\":\"DEMO\",\"condition\":\"DEMO\",\"source\":\"Isolated test\",\"checkedAt\":\"2026-11-10T10:00:00Z\",\"demo\":true}");
    mutate(quote);
    var rejected=false;try{QuoteDomain.Validate(quote,creating:true);}catch(ArgumentException){rejected=true;}
    Check(rejected,"Unknown quote contract property accepted");
}
// New business requirements apply on creation, while historical documents keep their values.
JsonObject ProductQuote() {
    var value=JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"contracts","example-quote.json")))!.AsObject();
    value["items"]=JsonNode.Parse("""[{"id":"synthetic-service","portfolioId":"delicia-fresas","name":"Delicia de fresas","image":"none","category":"pack","flavors":["vainilla","chocolate"],"presentation":"Caja marfil","scope":"Unknown.","description":"Contenido: vainilla, chocolate\nPresentación: Caja marfil\nAlcance: Unknown.","quantity":2,"priceCents":14400,"unit":"unidad"}]""");
    return value;
}
foreach(var mutate in new Action<JsonObject>[] {
    q=>q["eventDate"]="",q=>q["advancePercent"]=30,
    q=>{q["documentType"]="ruc";q["clientDocument"]="10999999994";},
    q=>q["items"]![0]!["priceCents"]=0,q=>q["items"]![0]!["unit"]="box",
    q=>q["items"]![0]!["flavors"]=JsonNode.Parse("[\"vainilla\",\"vainilla\"]"),
    q=>q["items"]![0]!["flavors"]=JsonNode.Parse("[\"vainilla\",\"chocolate\",\"café\",\"pistacho\",\"almendras\"]"),
    q=>q["items"]![0]!["presentation"]="",q=>q["items"]![0]!["description"]="Texto manipulado",
    q=>q["items"]![0]!["catalogId"]="minibox",
    q=>{q["items"]![0]!.AsObject().Remove("portfolioId");q["items"]![0]!.AsObject().Remove("flavors");q["items"]![0]!.AsObject().Remove("presentation");q["items"]![0]!.AsObject().Remove("scope");}
}) {
    var q=ProductQuote();mutate(q);var rejected=false;
    try{QuoteDomain.Validate(JsonNode.Parse(q.ToJsonString()),creating:true);}catch(ArgumentException){rejected=true;}
    Check(rejected,"Creation accepted missing date, wrong advance or manipulated product");
}
var validProduct=ProductQuote();validProduct["items"]![0]!["scope"]="";
Check(QuoteDomain.S(QuoteDomain.Validate(validProduct,creating:true)["items"]![0]!,"scope")=="Unknown.","Optional scope did not canonicalize");
var historicalProduct=ProductQuote();historicalProduct["eventDate"]="";historicalProduct["advancePercent"]=30;historicalProduct["items"]![0]!["priceCents"]=15000;
Check(QuoteDomain.N(QuoteDomain.Validate(JsonNode.Parse(historicalProduct.ToJsonString()))["items"]![0]!,"priceCents")==15000,"Historical tariff was rewritten");
// Promotion is immutable on historical reads, and independently authorized on creation.
JsonObject PromotionQuote(string eventDate="2026-11-30") {
    var value=ProductQuote();value["issued"]="2026-11-23";value["validUntil"]="2026-12-14";value["eventDate"]=eventDate;
    value["promotion"]=JsonNode.Parse("""{"campaignId":"navidad-2026","percent":20}""");return value;
}
var campaignNow=DateTimeOffset.Parse("2026-11-23T17:00:00Z",System.Globalization.CultureInfo.InvariantCulture);
foreach(var eventDate in new[]{"2026-11-30","2026-12-01","2026-12-31","2027-01-02"})
    Check(QuoteDomain.N(QuoteDomain.Validate(PromotionQuote(eventDate),creating:true,allowPromotion:true,now:campaignNow)["promotion"]!,"percent")==20,"Eligible event endpoint rejected");
foreach(var scenario in new[]{
    (Entitled:false,Clock:campaignNow,Event:"2026-11-30"),
    (Entitled:true,Clock:DateTimeOffset.Parse("2026-11-23T04:59:59Z"),Event:"2026-11-30"),
    (Entitled:true,Clock:DateTimeOffset.Parse("2027-01-03T05:00:00Z"),Event:"2026-11-30"),
    (Entitled:true,Clock:campaignNow,Event:"2026-11-29"),
    (Entitled:true,Clock:campaignNow,Event:"2027-01-03")
}){
    var rejected=false;try{QuoteDomain.Validate(PromotionQuote(scenario.Event),creating:true,allowPromotion:scenario.Entitled,now:scenario.Clock);}catch(ArgumentException){rejected=true;}
    Check(rejected,"Unauthorized, expired or out-of-event-range promotion accepted");
}
foreach(var clock in new[]{"2026-11-23T05:00:00Z","2027-01-03T04:59:59Z"})
    Check(QuoteDomain.Validate(PromotionQuote(),creating:true,allowPromotion:true,now:DateTimeOffset.Parse(clock))["promotion"]!=null,"Peru day boundary rejected");
var promotedTotals=QuoteDomain.Totals(QuoteDomain.Validate(PromotionQuote(),creating:true,allowPromotion:true,now:campaignNow));
Check(promotedTotals["discount"]==5760 && promotedTotals["netServices"]==23040 && promotedTotals["tax"]==4147 && promotedTotals["total"]==27187 && promotedTotals["advance"]==13594,"Discount cent parity failed");
var deliveredPromo=PromotionQuote();deliveredPromo["locationMode"]="on_location";deliveredPromo["provinceId"]="1501";deliveredPromo["districtId"]="150130";deliveredPromo["address"]="Referencia QA";
var deliveredTotals=QuoteDomain.Totals(QuoteDomain.Validate(deliveredPromo,creating:true,allowPromotion:true,now:campaignNow));
Check(deliveredTotals["mobility"]==1152 && deliveredTotals["base"]==24192 && deliveredTotals["tax"]==4355 && deliveredTotals["total"]==28547,"Discount must precede mobility and IGV");
Check(QuoteDomain.Validate(PromotionQuote(),now:DateTimeOffset.Parse("2028-01-01T00:00:00Z"))["promotion"]!=null,"Expired campaign broke a historical document");
foreach(var meta in new[]{"""{"campaignId":"other","percent":20}""","""{"campaignId":"navidad-2026","percent":100}""","""{"campaignId":"navidad-2026","percent":20,"extra":true}"""}){
    var candidate=PromotionQuote();candidate["promotion"]=JsonNode.Parse(meta);var rejected=false;
    try{QuoteDomain.Validate(candidate,creating:true,allowPromotion:true,now:campaignNow);}catch(ArgumentException){rejected=true;}
    Check(rejected,"Manipulated promotion metadata accepted");
}
// Regression for stable paging, legacy/corrupt rows and owner separation.
var historyRoot = Directory.CreateTempSubdirectory("cotiza-history-test-");
try
{
    var database = Path.Combine(historyRoot.FullName, "history.sqlite");
    var store = new QuoteStore(database);
    var payload = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"contracts","example-quote.json")))!.AsObject();
    const string timestamp = "2026-11-01T12:00:00.000Z";
    string Id(int value) => $"00000000-0000-4000-8000-{value:D12}";
    var oldPayload = payload.DeepClone().AsObject();
    oldPayload["projectType"] = "navidad";
    using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
    {
        db.Open();
        using var transaction = db.BeginTransaction();
        for (var index = 1; index <= 46; index++)
        {
            using var statement = db.CreateCommand();
            statement.Transaction = transaction;
            statement.CommandText = "INSERT INTO quotes VALUES ($id,$owner,$payload,$total,$created)";
            statement.Parameters.AddWithValue("$id", Id(index));
            statement.Parameters.AddWithValue("$owner", index == 46 ? "history-bob" : "history-alice");
            var serialized = index == 7 ? "{" : index == 8 ? oldPayload.ToJsonString() :
                index == 9 ? new string('x', QuoteHistory.PayloadLimit + 1) : payload.ToJsonString();
            statement.Parameters.AddWithValue("$payload", serialized);
            statement.Parameters.AddWithValue("$total", index == 10 ? (object)"invalid-total" : 12345L);
            statement.Parameters.AddWithValue("$created", timestamp);
            statement.ExecuteNonQuery();
        }
        transaction.Commit();
    }
    var first = store.List("history-alice");
    Check(first.Quotes.Count == 20 && first.NextCursor is not null, "History page is not bounded to twenty records");
    Check(first.Quotes[0].Id == Id(45) && first.Quotes[^1].Id == Id(26), "History tie order is unstable");
    Check(QuoteHistory.TryReadCursor(new Microsoft.Extensions.Primitives.StringValues(first.NextCursor), out var cursor) &&
          cursor == new HistoryCursor(timestamp, Id(26)), "History cursor does not preserve its sorting boundary");
    var compatibleCursor = "v1." + Convert.ToBase64String(Encoding.UTF8.GetBytes(timestamp + "|" + Id(26)))
        .TrimEnd('=').Replace('+','-').Replace('/','_');
    Check(first.NextCursor == compatibleCursor, "History cursor differs from the cross-backend format");
    var newRecord = JsonSerializer.SerializeToNode(store.Save("history-alice", payload))!.AsObject();
    var second = store.List("history-alice", cursor);
    Check(second.Quotes.Count == 20 && second.Quotes[0].Id == Id(25) && second.Quotes[^1].Id == Id(6),
          "Concurrent head insert caused a repeated or missing record on the next history page");
    Check(second.Quotes.Single(row => row.Id == Id(7)).Quote is null, "Malformed JSON blocked or contaminated the history page");
    Check(second.Quotes.Single(row => row.Id == Id(8)).Quote?["projectType"]?.GetValue<string>() == "navidad",
          "Legacy quote was discarded instead of being available for individual UI classification");
    Check(second.Quotes.Single(row => row.Id == Id(9)).Quote is null, "Oversized stored payload bypassed the history response bound");
    Check(second.Quotes.Single(row => row.Id == Id(10)).TotalCents is null, "Invalid stored total blocked or falsified the history page");
    Check(QuoteHistory.TryReadCursor(new Microsoft.Extensions.Primitives.StringValues(second.NextCursor), out var finalCursor),
          "Second history cursor is invalid");
    var third = store.List("history-alice", finalCursor);
    Check(third.Quotes.Count == 5 && third.NextCursor is null, "Last history page is incomplete or has a spurious cursor");
    var allIds = first.Quotes.Concat(second.Quotes).Concat(third.Quotes).Select(row => row.Id).ToArray();
    Check(allIds.Length == 45 && allIds.Distinct().Count() == 45, "History traversal duplicated or omitted existing quotes");
    Check(!allIds.Contains(newRecord["id"]!.GetValue<string>()), "Cursor traversal restarted at a newer inserted quote");
    var refreshed = store.List("history-alice");
    Check(refreshed.Quotes[0].Id == newRecord["id"]!.GetValue<string>(), "Refreshing history failed to include the new head record");
    var bob = store.List("history-bob");
    Check(bob.Quotes.Count == 1 && bob.Quotes[0].Id == Id(46), "History leaked another owner's records");
    Check(store.List("history-bob", cursor).Quotes.Count == 0, "A foreign cursor granted access to another owner's quotes");
    Check(store.List("history-alice' OR 1=1 --").Quotes.Count == 0, "Owner SQL input changed the history query");
    Check(QuoteHistory.TryReadCursor(Microsoft.Extensions.Primitives.StringValues.Empty, out var emptyCursor) &&
          emptyCursor is null, "Missing history cursor did not select the first page");
    foreach (var invalid in new[] {
        "", "v0."+compatibleCursor[3..], compatibleCursor+"=", "v1."+new string('A',82),
        "v1."+Convert.ToBase64String(Encoding.UTF8.GetBytes("2026-02-30T12:00:00.000Z|"+Id(26))).TrimEnd('=').Replace('+','-').Replace('/','_'),
        "v1."+Convert.ToBase64String(Encoding.UTF8.GetBytes(timestamp+"|00000000-0000-4000-8000-INVALIDVALUE")).TrimEnd('=').Replace('+','-').Replace('/','_')
    })
        Check(!QuoteHistory.TryReadCursor(new Microsoft.Extensions.Primitives.StringValues(invalid), out _),
              "Malformed history cursor was accepted");
    Check(!QuoteHistory.TryReadCursor(new Microsoft.Extensions.Primitives.StringValues(new[] { compatibleCursor, compatibleCursor }), out _),
          "Duplicate history cursor parameters were accepted");
}
finally
{
    SqliteConnection.ClearAllPools();
    historyRoot.Delete(recursive: true);
}
var backupRoot = Directory.CreateTempSubdirectory("cotiza-backup-test-");
try
{
    var origin = Path.Combine(backupRoot.FullName, "quotes.sqlite");
    var store = new QuoteStore(origin);
    var quote = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"contracts","example-quote.json")))!.AsObject();
    store.Save("test-owner", quote);
    var backup = new QuoteBackup(origin);
    var day = new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero);
    Check(backup.CreateIfDue(day), "First backup missing");
    Check(!new QuoteBackup(origin).CreateIfDue(day.AddHours(23)), "Restart created backup before 24 hours");
    var folder = Path.Combine(backupRoot.FullName, "backups");
    var otherFile = Path.Combine(folder, "manual.sqlite");
    File.WriteAllText(otherFile, "unmanaged");
    for (var i = 1; i <= 8; i++)
        Check(backup.CreateIfDue(day.AddDays(i)), "Scheduled backup missing");
    var snapshots = Directory.GetFiles(folder, "cotiza-*.sqlite").Order(StringComparer.Ordinal).ToArray();
    Check(snapshots.Length == 7 && snapshots[0].Contains("20261103T"), "Retention must keep latest seven backups");
    Check(File.Exists(otherFile), "Backup retention touched an unmanaged file");
    using var meta = JsonDocument.Parse(File.ReadAllBytes(snapshots[^1] + ".metadata.json"));
    Check(meta.RootElement.GetProperty("schemaVersion").GetInt32() == 1 &&
          meta.RootElement.GetProperty("sha256").GetString()?.Length == 64, "Incompatible snapshot metadata");
    using var restored = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = snapshots[^1], Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
    restored.Open();
    using var statement = restored.CreateCommand();
    statement.CommandText = "SELECT count(*) FROM quotes WHERE owner='test-owner'";
    Check(Convert.ToInt64(statement.ExecuteScalar()) == 1, "WAL snapshot lost a committed quote");
}
finally
{
    SqliteConnection.ClearAllPools();
    backupRoot.Delete(recursive: true);
}
var damagedBackupRoot = Directory.CreateTempSubdirectory("cotiza-backup-integrity-test-");
try
{
    var origin = Path.Combine(damagedBackupRoot.FullName,"quotes.sqlite");
    var store = new QuoteStore(origin);
    var quote = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"contracts","example-quote.json")))!.AsObject();
    store.Save("synthetic-integrity-owner",quote);
    var backup = new QuoteBackup(origin);
    var start = new DateTimeOffset(2026,11,1,3,0,0,TimeSpan.Zero);
    Check(backup.CreateIfDue(start),"Integrity fixture snapshot was not created");
    var directory = Path.Combine(damagedBackupRoot.FullName,"backups");
    var firstSnapshot = Directory.GetFiles(directory,"cotiza-*.sqlite").Single();
    var originalLength = new FileInfo(firstSnapshot).Length;
    using (var stream = new FileStream(firstSnapshot,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
    {
        stream.Position = stream.Length-1;
        var originalByte = stream.ReadByte();
        stream.Position--;
        stream.WriteByte((byte)(originalByte^1));
        stream.Flush(flushToDisk:true);
    }
    Check(new FileInfo(firstSnapshot).Length==originalLength,"Integrity fixture changed snapshot size");
    Check(backup.CreateIfDue(start.AddMinutes(1)),"Changed snapshot hash delayed replacement until the next daily interval");
    var replacement = Directory.GetFiles(directory,"cotiza-*.sqlite").Single(path=>path!=firstSnapshot);
    using var copy = new SqliteConnection(new SqliteConnectionStringBuilder
        {DataSource=replacement,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
    copy.Open();
    using var statement = copy.CreateCommand();
    statement.CommandText = "PRAGMA integrity_check";
    Check((string?)statement.ExecuteScalar()=="ok","Replacement snapshot did not preserve source integrity");
    Check(!backup.CreateIfDue(start.AddMinutes(2)),"Valid replacement failed to resume the daily interval");
}
finally
{
    SqliteConnection.ClearAllPools();
    damagedBackupRoot.Delete(recursive:true);
}
var configuredBackupRoot = Directory.CreateTempSubdirectory("cotiza-configured-backup-test-");
try
{
    var origin = Path.Combine(configuredBackupRoot.FullName, "quotes.sqlite");
    var defaults = BackupOptions.From(Config(), origin);
    Check(defaults.Directory == Path.Combine(configuredBackupRoot.FullName, "backups") &&
          defaults.Interval == TimeSpan.FromHours(24) && defaults.Keep == 7 && defaults.Enabled,
          "Default backup configuration changed");
    var blank = BackupOptions.From(Config(new(){{"BACKUP_INTERVAL_HOURS"," "},{"BACKUP_KEEP",""},{"BACKUP_DIR"," "}}), origin);
    Check(blank == defaults, "Blank optional backup settings did not use defaults");
    var relative = BackupOptions.From(Config(new(){{"BACKUP_DIR","relative-backup-settings-test"}}), origin);
    Check(relative.Directory == Path.GetFullPath("relative-backup-settings-test"), "Relative backup directory was not canonicalized");
    foreach (var entry in new[]
    {
        ("BACKUP_INTERVAL_HOURS", "-1"), ("BACKUP_INTERVAL_HOURS", "169"),
        ("BACKUP_INTERVAL_HOURS", "1.5"), ("BACKUP_INTERVAL_HOURS", "+2"),
        ("BACKUP_INTERVAL_HOURS", "10000"), ("BACKUP_INTERVAL_HOURS", "١"),
        ("BACKUP_KEEP", "0"), ("BACKUP_KEEP", "366"), ("BACKUP_KEEP", "7.0"),
        ("BACKUP_KEEP", "10000"), ("BACKUP_DIR", "invalid\0directory"),
        ("BACKUP_DIR", "invalid\ndirectory")
    })
    {
        var rejected = false;
        try { BackupOptions.From(Config(new(){{entry.Item1,entry.Item2}}), origin); }
        catch (InvalidOperationException error) { rejected = !error.Message.Contains(entry.Item2); }
        Check(rejected, "Invalid backup configuration was accepted or included its value in the error");
    }
    var disabledDirectory = Path.Combine(configuredBackupRoot.FullName, "disabled");
    var disabledOptions = BackupOptions.From(Config(new()
        {{"BACKUP_INTERVAL_HOURS","0"},{"BACKUP_DIR",disabledDirectory}}), origin);
    var disabled = new QuoteBackup(origin, disabledOptions);
    Check(!disabled.Enabled && !disabled.CreateIfDue(DateTimeOffset.UtcNow) && !Directory.Exists(disabledDirectory),
          "Disabled backup accessed the database or created a directory");
    var store = new QuoteStore(origin);
    var payload = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"contracts","example-quote.json")))!.AsObject();
    store.Save("configured-backup-owner", payload);
    var custom = BackupOptions.From(Config(new()
        {{"BACKUP_INTERVAL_HOURS","2"},{"BACKUP_KEEP","2"},
         {"BACKUP_DIR",Path.Combine(configuredBackupRoot.FullName,"custom")}}), origin);
    var backup = new QuoteBackup(origin, custom);
    var start = new DateTimeOffset(2026,11,1,3,0,0,TimeSpan.Zero);
    Check(backup.CreateIfDue(start), "Custom backup directory did not receive its first snapshot");
    Check(!backup.CreateIfDue(start.AddHours(1)), "Custom interval created a snapshot too early");
    Check(backup.CreateIfDue(start.AddHours(2)) && backup.CreateIfDue(start.AddHours(4)), "Custom interval was not used");
    var snapshots = Directory.GetFiles(custom.Directory,"cotiza-*.sqlite").Order(StringComparer.Ordinal).ToArray();
    Check(snapshots.Length == 2 && snapshots[0].Contains("20261101T050000000Z"), "Custom retention did not keep the latest two valid snapshots");
    Check(!new QuoteBackup(origin,custom).CreateIfDue(start.AddHours(5)), "Restart forgot the last valid snapshot under custom settings");
    Check(!Directory.Exists(defaults.Directory), "Custom configuration wrote to the default directory");

    // A deterministic clock injects an unexpected failure, then drives the next hourly check.
    var workerDirectory = Path.Combine(configuredBackupRoot.FullName,"worker");
    var workerBackup = new QuoteBackup(origin, custom with { Directory = workerDirectory });
    var clock = new BackupTestClock(start);
    var logger = new BackupTestLogger();
    using (var worker = new QuoteBackupWorker(workerBackup,clock,logger))
    {
        await worker.StartAsync(CancellationToken.None);
        var warning = await logger.Warning.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(warning.Contains(nameof(InvalidOperationException)) && !warning.Contains("PRIVATE-TEST-DETAIL"),
              "Unexpected backup failure was not sanitized");
        Check(worker.ExecuteTask is { IsFaulted:false,IsCompleted:false }, "Unexpected backup failure stopped its worker");
        clock.Tick();
        await logger.Information.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(Directory.GetFiles(workerDirectory,"cotiza-*.sqlite").Length == 1, "Worker did not retry after an unexpected failure");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await worker.StopAsync(deadline.Token);
        Check(worker.ExecuteTask is { IsCompleted:true,IsFaulted:false }, "Worker cancellation did not complete cleanly");
    }
    var disabledClock = new BackupTestClock(start);
    var disabledLogger = new BackupTestLogger();
    using (var worker = new QuoteBackupWorker(disabled,disabledClock,disabledLogger))
    {
        await worker.StartAsync(CancellationToken.None);
        await disabledLogger.Information.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);
        Check(disabledClock.Reads == 0 && !disabledClock.TimerCreated && disabledLogger.WarningCount == 0,
              "Disabled worker created a timer or attempted a backup");
    }
}
finally
{
    SqliteConnection.ClearAllPools();
    configuredBackupRoot.Delete(recursive:true);
}
Console.WriteLine($"PASS: {assertions} .NET backend and backup assertions");

sealed class TestEnvironment:IHostEnvironment {
    public string EnvironmentName {get;set;}="Production";
    public string ApplicationName {get;set;}="SecurityChecks";
    public string ContentRootPath {get;set;}=Directory.GetCurrentDirectory();
    public IFileProvider ContentRootFileProvider {get;set;}=new NullFileProvider();
}
sealed class StaticHandler(int status,string body):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation)=>Task.FromResult(new HttpResponseMessage((HttpStatusCode)status){Content=new StringContent(body,Encoding.UTF8,"application/json")});
}

sealed class BackupTestClock(DateTimeOffset now) : TimeProvider
{
    BackupTestTimer? timer;
    int reads;
    public int Reads => reads;
    public bool TimerCreated => timer is not null;
    public override DateTimeOffset GetUtcNow()
    {
        if (Interlocked.Increment(ref reads) == 1)
            throw new InvalidOperationException("PRIVATE-TEST-DETAIL");
        return now;
    }
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != TimeSpan.FromHours(1) || period != dueTime)
            throw new InvalidOperationException("Unexpected scheduler period");
        timer = new BackupTestTimer(callback,state);
        return timer;
    }
    public void Tick() => (timer ?? throw new InvalidOperationException("Worker timer missing")).Fire();
}

sealed class BackupTestTimer(TimerCallback callback, object? state) : ITimer
{
    bool disposed;
    public bool Change(TimeSpan dueTime,TimeSpan period) => !disposed;
    public void Fire() { if (!disposed) callback(state); }
    public void Dispose() => disposed = true;
    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

sealed class BackupTestLogger : ILogger<QuoteBackupWorker>
{
    public readonly TaskCompletionSource<string> Warning = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource<string> Information = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int warningCount;
    public int WarningCount => warningCount;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level,EventId eventId,TState state,Exception? error,Func<TState,Exception?,string> formatter)
    {
        var message = formatter(state,error);
        if (level == LogLevel.Warning)
        {
            Interlocked.Increment(ref warningCount);
            Warning.TrySetResult(message);
        }
        if (level == LogLevel.Information) Information.TrySetResult(message);
    }
}
