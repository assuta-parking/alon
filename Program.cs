using Microsoft.Data.SqlClient;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseAuthorization();

app.MapStaticAssets();

app.MapRazorPages()
   .WithStaticAssets();

app.MapPost("/save-member", async (
    HttpRequest request,
    IConfiguration configuration) =>
{
    var member =
        await request.ReadFromJsonAsync<MemberRequest>();

    if (member == null)
        return Results.BadRequest();

    string cs =
        configuration.GetConnectionString("DefaultConnection")
        ?? "";

    using SqlConnection connection = new(cs);

    connection.Open();

    string sql = @"
        INSERT INTO Oncology
        (
            FullName,
            TZ,
            CarNumber
        )
        VALUES
        (
            @FullName,
            @TZ,
            @CarNumber
        )";

    using SqlCommand command =
        new(sql, connection);

    command.Parameters.AddWithValue(
        "@FullName",
        member.FullName);

    command.Parameters.AddWithValue(
        "@TZ",
        member.TZ);

    command.Parameters.AddWithValue(
        "@CarNumber",
        member.CarNumber);

    command.ExecuteNonQuery();

    return Results.Ok("נשמר בהצלחה");
});



app.MapGet("/search-member",
    (string term, IConfiguration configuration) =>
    {
        string cs =
            configuration.GetConnectionString("DefaultConnection")
            ?? "";

        List<object> results = new();

        using SqlConnection connection = new(cs);

        connection.Open();

        string sql = @"
        SELECT
    ID,
    FullName,
    TZ,
    CarNumber,
    BenutzerNr,
    KartenNr
FROM Oncology
        WHERE
            FullName LIKE @term
            OR TZ LIKE @term
            OR CarNumber LIKE @term";

        using SqlCommand command =
            new(sql, connection);

        command.Parameters.AddWithValue(
            "@term",
            "%" + term + "%");

        using SqlDataReader reader =
            command.ExecuteReader();

        while (reader.Read())
        {
            results.Add(new
            {
                id = Convert.ToInt32(reader["ID"]),
                fullName = reader["FullName"].ToString(),
                tz = reader["TZ"].ToString(),
                carNumber = reader["CarNumber"].ToString(),
                benutzerNr = Convert.ToInt32(reader["BenutzerNr"]),
                kartenNr = Convert.ToInt32(reader["KartenNr"])
            });
        }

        return Results.Json(results);
    });


app.MapPost("/delete-member", async (
    DeleteRequest request,
    IConfiguration configuration) =>
{
    string cs =
        configuration.GetConnectionString("DefaultConnection")
        ?? "";

    using SqlConnection connection = new(cs);

    await connection.OpenAsync();

    using SqlTransaction tran =
        connection.BeginTransaction();

    try
    {
        using var cmd1 = new SqlCommand(@"
DELETE FROM KENNZEICHEN
WHERE BenutzerNr = @BenutzerNr",
            connection, tran);

        cmd1.Parameters.AddWithValue(
            "@BenutzerNr",
            request.BenutzerNr);

        await cmd1.ExecuteNonQueryAsync();


        using var cmd2 = new SqlCommand(@"
DELETE FROM MVKARTE
WHERE KartenNr = @KartenNr",
            connection, tran);

        cmd2.Parameters.AddWithValue(
            "@KartenNr",
            request.KartenNr);

        await cmd2.ExecuteNonQueryAsync();


        using var cmd3 = new SqlCommand(@"
DELETE FROM BENUTZER
WHERE BenutzerNr = @BenutzerNr",
            connection, tran);

        cmd3.Parameters.AddWithValue(
            "@BenutzerNr",
            request.BenutzerNr);

        await cmd3.ExecuteNonQueryAsync();


        using var cmd4 = new SqlCommand(@"
DELETE FROM ONCOLOGY
WHERE ID = @ID",
            connection, tran);

        cmd4.Parameters.AddWithValue(
            "@ID",
            request.Id);

        await cmd4.ExecuteNonQueryAsync();

        tran.Commit();

        return Results.Ok("נמחק");
    }
    catch (Exception ex)
    {
        tran.Rollback();

        return Results.BadRequest(ex.Message);
    }
});

app.Run();

public class MemberRequest
{
    public string FullName { get; set; } = "";

    public string TZ { get; set; } = "";

    public string CarNumber { get; set; } = "";
}


public class DeleteRequest
{
    public int Id { get; set; }

    public int BenutzerNr { get; set; }

    public int KartenNr { get; set; }
}