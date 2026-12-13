using Microsoft.Data.SqlClient;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorPages();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();
app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages().WithStaticAssets();

app.MapPost("/save-member", async (HttpRequest request, IConfiguration configuration, ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("SaveMember");
    MemberRequest? member;

    try
    {
        member = await request.ReadFromJsonAsync<MemberRequest>();
    }
    catch
    {
        return Results.BadRequest("בקשה לא תקינה");
    }

    if (member == null || string.IsNullOrWhiteSpace(member.CarNumber))
        return Results.BadRequest("חובה להזין מספר רכב");

    string cs = configuration.GetConnectionString("LprConnection") ?? "";

    string fullName = (member.FullName ?? "").Trim();
    string firstName = fullName;
    string lastName = "";
    int spaceIndex = fullName.IndexOf(' ');
    if (spaceIndex > 0)
    {
        firstName = fullName.Substring(0, spaceIndex).Trim();
        lastName = fullName.Substring(spaceIndex + 1).Trim();
    }



    DateTime endDate = new DateTime(2099, 12, 31, 23, 59, 59);
    if (!string.IsNullOrWhiteSpace(member.EndDate) && DateTime.TryParse(member.EndDate, out DateTime parsedEnd))
    {
        endDate = parsedEnd.Date.AddDays(1).AddSeconds(-1);
    }



    using SqlConnection connection = new(cs);
    await connection.OpenAsync();
    using SqlTransaction tran = connection.BeginTransaction();

    try
    {
        Guid visitorId = Guid.NewGuid();
        Guid authorizedVisitorId = Guid.NewGuid();
        Guid registeredMemberId = Guid.NewGuid();

        Guid departmentId;
        if (!Guid.TryParse(member.DepartmentId, out departmentId))
        {
            using var deptCmd = new SqlCommand("SELECT TOP 1 DepartmentId FROM Departments", connection, tran);
            var deptRes = await deptCmd.ExecuteScalarAsync();
            if (deptRes == null || deptRes == DBNull.Value)
                return Results.Problem("לא נמצאו מחלקות במערכת");
            departmentId = (Guid)deptRes;
        }

        Guid visitorTypeId;
        using (var typeCmd = new SqlCommand(@"
            SELECT TOP 1 v.VisitorTypeId
            FROM Visitors v
            JOIN AuthorizedVisitors av ON av.VisitorId = v.VisitorId
            JOIN RegisteredMembers rm ON rm.AuthorizedVisitorId = av.AuthorizedVisitorId
            WHERE v.VisitorTypeId IS NOT NULL", connection, tran))
        {
            var typeRes = await typeCmd.ExecuteScalarAsync();
            if (typeRes == null || typeRes == DBNull.Value)
            {
                using var fallbackTypeCmd = new SqlCommand("SELECT TOP 1 VisitorTypeId FROM VisitorTypes", connection, tran);
                typeRes = await fallbackTypeCmd.ExecuteScalarAsync();
            }
            if (typeRes == null || typeRes == DBNull.Value)
                return Results.Problem("לא נמצא סוג מבקר במערכת");

            visitorTypeId = (Guid)typeRes;
        }





        using (var visCmd = new SqlCommand(@"
            INSERT INTO Visitors (VisitorId, VisitorTypeId, Name, LastName, IdNumber, PhoneNumber1, IsAnonymousVisitor, IsSiteVisitor, Active)
            VALUES (@VisitorId, @VisitorTypeId, @Name, @LastName, @IdNumber, @Phone1, 0, 0, 1)", connection, tran))
        {
            visCmd.Parameters.AddWithValue("@VisitorId", visitorId);
            visCmd.Parameters.AddWithValue("@VisitorTypeId", visitorTypeId);
            visCmd.Parameters.AddWithValue("@Name", firstName);
            visCmd.Parameters.AddWithValue("@LastName", lastName);
            visCmd.Parameters.AddWithValue("@IdNumber", (member.TZ ?? "").Trim());
            visCmd.Parameters.AddWithValue("@Phone1", (member.PhoneNumber ?? "").Trim());
            await visCmd.ExecuteNonQueryAsync();
        }

        using (var avCmd = new SqlCommand(@"
            INSERT INTO AuthorizedVisitors (AuthorizedVisitorId, VisitorId, ElapsedEntrancesOffset)
            VALUES (@AuthorizedVisitorId, @VisitorId, 0)", connection, tran))
        {
            avCmd.Parameters.AddWithValue("@AuthorizedVisitorId", authorizedVisitorId);
            avCmd.Parameters.AddWithValue("@VisitorId", visitorId);
            await avCmd.ExecuteNonQueryAsync();
        }






        using (var rmCmd = new SqlCommand(@"
            INSERT INTO RegisteredMembers (RegisteredMemberId, AuthorizedVisitorId, DepartmentId, IsDepartmentMember, IsDeleted)
            VALUES (@RegisteredMemberId, @AuthorizedVisitorId, @DepartmentId, 1, 0)", connection, tran))
        {
            rmCmd.Parameters.AddWithValue("@RegisteredMemberId", registeredMemberId);
            rmCmd.Parameters.AddWithValue("@AuthorizedVisitorId", authorizedVisitorId);
            rmCmd.Parameters.AddWithValue("@DepartmentId", departmentId);
            await rmCmd.ExecuteNonQueryAsync();
        }

        Guid carTypeId = Guid.Parse("9920CEBA-4DA7-4614-B888-8E39210230B7");
        using (var carCmd = new SqlCommand(@"
            INSERT INTO RegisteredCars
            (
                CarId, VisitorId, CarNumber, CarTypeId,
                CreationTime, IsPresent, Active, IsRestrict,
                StartDate, EndDate, IsDeleted
            )
            VALUES
            (
                NEWID(), @VisitorId, @CarNumber, @CarTypeId,
                GETDATE(), 0, 1, 0,
                GETDATE(), @EndDate, 0
            )", connection, tran))
        {
            carCmd.Parameters.AddWithValue("@VisitorId", visitorId);
            carCmd.Parameters.AddWithValue("@CarNumber", member.CarNumber.Trim());
            carCmd.Parameters.AddWithValue("@CarTypeId", carTypeId);
            carCmd.Parameters.AddWithValue("@EndDate", endDate);
            await carCmd.ExecuteNonQueryAsync();
        }

        await tran.CommitAsync();
        return Results.Ok("המנוי נשמר בהצלחה");
    }
    catch (Exception ex)
    {
        await tran.RollbackAsync();
        logger.LogError(ex, "Failed to save new LPR member");
        return Results.Problem("שגיאה בשמירת המנוי: " + ex.Message);
    }
});

app.MapGet("/search-member",
    async (string term, IConfiguration configuration, ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("SearchMember");
    var correlationId = Guid.NewGuid();

    string cs = configuration.GetConnectionString("LprConnection") ?? "";

    const string sql = @"
SELECT
    rm.RegisteredMemberId,
    rm.DepartmentId,
    v.Name,
    v.LastName,
    v.IdNumber,

    CASE
        WHEN v.PhoneNumber1 IS NOT NULL
             AND v.PhoneNumber1 <> ''
             AND v.PhoneNumber2 IS NOT NULL
             AND v.PhoneNumber2 <> ''
        THEN v.PhoneNumber1 + ', ' + v.PhoneNumber2

        WHEN v.PhoneNumber1 IS NOT NULL
             AND v.PhoneNumber1 <> ''
        THEN v.PhoneNumber1

        ELSE v.PhoneNumber2
    END AS PhoneNumber,

    d.Name AS DepartmentName,

    STRING_AGG(
        CAST(rc.CarNumber AS varchar(20)),
        ', '
    ) AS Cars,

    CONVERT(
        varchar(10),
        MIN(rc.EndDate),
        103
    ) AS MembershipEndDate

FROM RegisteredMembers rm

JOIN Departments d
    ON d.DepartmentId = rm.DepartmentId

JOIN AuthorizedVisitors av
    ON av.AuthorizedVisitorId = rm.AuthorizedVisitorId

JOIN Visitors v
    ON v.VisitorId = av.VisitorId

LEFT JOIN RegisteredCars rc
    ON rc.VisitorId = av.VisitorId
    AND rc.IsDeleted = 0
    AND rc.Active = 1

WHERE
    rm.IsDeleted = 0
    AND (
        v.Name LIKE @term
        OR v.LastName LIKE @term
        OR v.IdNumber LIKE @term
        OR CAST(rc.CarNumber AS varchar(20)) LIKE @term
    )

GROUP BY
    rm.RegisteredMemberId,
    rm.DepartmentId,
    v.Name,
    v.LastName,
    v.IdNumber,

    CASE
        WHEN v.PhoneNumber1 IS NOT NULL
             AND v.PhoneNumber1 <> ''
             AND v.PhoneNumber2 IS NOT NULL
             AND v.PhoneNumber2 <> ''
        THEN v.PhoneNumber1 + ', ' + v.PhoneNumber2

        WHEN v.PhoneNumber1 IS NOT NULL
             AND v.PhoneNumber1 <> ''
        THEN v.PhoneNumber1

        ELSE v.PhoneNumber2
    END,

    d.Name



HAVING COUNT(rc.CarId) > 0
ORDER BY CASE WHEN MIN(rc.EndDate) IS NULL THEN 1 ELSE 0 END, MIN(rc.EndDate) ASC";



    List<object> results = new();

    try
    {
        using SqlConnection connection = new(cs);
        await connection.OpenAsync();

        using SqlCommand command = new(sql, connection);

        command.Parameters.AddWithValue("@term", "%" + term + "%");

        using SqlDataReader reader = await command.ExecuteReaderAsync();

        int registeredMemberIdOrdinal = reader.GetOrdinal("RegisteredMemberId");
        int departmentIdOrdinal = reader.GetOrdinal("DepartmentId");
        int nameOrdinal = reader.GetOrdinal("Name");
        int lastNameOrdinal = reader.GetOrdinal("LastName");
        int idNumberOrdinal = reader.GetOrdinal("IdNumber");
        int phoneNumberOrdinal = reader.GetOrdinal("PhoneNumber");
        int departmentNameOrdinal = reader.GetOrdinal("DepartmentName");
        int carsOrdinal = reader.GetOrdinal("Cars");
        int membershipEndDateOrdinal = reader.GetOrdinal("MembershipEndDate");

        while (await reader.ReadAsync())
        {
            results.Add(new
            {
                registeredMemberId = reader.IsDBNull(registeredMemberIdOrdinal) ? null : reader.GetValue(registeredMemberIdOrdinal).ToString(),
                departmentId = reader.IsDBNull(departmentIdOrdinal) ? null : reader.GetValue(departmentIdOrdinal).ToString(),
                name = reader.IsDBNull(nameOrdinal) ? null : reader.GetString(nameOrdinal),
                lastName = reader.IsDBNull(lastNameOrdinal) ? null : reader.GetString(lastNameOrdinal),
                idNumber = reader.IsDBNull(idNumberOrdinal) ? null : reader.GetValue(idNumberOrdinal).ToString(),
                phoneNumber = reader.IsDBNull(phoneNumberOrdinal) ? null : reader.GetString(phoneNumberOrdinal),

                departmentName = reader.IsDBNull(departmentNameOrdinal) ? null : reader.GetString(departmentNameOrdinal),
                cars = reader.IsDBNull(carsOrdinal) ? null : reader.GetString(carsOrdinal),
                membershipEndDate = reader.IsDBNull(membershipEndDateOrdinal) ? null : reader.GetString(membershipEndDateOrdinal)
            });
        }

        return Results.Json(results);
    }
    catch (SqlException ex)
    {
        logger.LogError(ex, "Failed to search members. CorrelationId: {CorrelationId}", correlationId);
        return Results.Problem(
            detail: "אירעה שגיאה בחיפוש",
            statusCode: StatusCodes.Status500InternalServerError);
    }
});



app.MapGet("/departments", async (IConfiguration configuration) =>
{
    string cs = configuration.GetConnectionString("LprConnection") ?? "";
    List<object> list = new();

    using SqlConnection connection = new(cs);
    await connection.OpenAsync();

    using SqlCommand command = new(@"
        SELECT DepartmentId, Name
        FROM Departments
        WHERE Name IS NOT NULL AND LTRIM(RTRIM(Name)) <> ''
        ORDER BY Name COLLATE Hebrew_CI_AS ASC", connection);

    using SqlDataReader reader = await command.ExecuteReaderAsync();

    while (await reader.ReadAsync())
    {
        list.Add(new
        {
            departmentId = reader.GetValue(0).ToString(),
            name = reader.GetString(1).Trim()
        });
    }

    return Results.Json(list);
});

app.MapPost("/update-member", async (
    UpdateLprMemberRequest request,
    IConfiguration configuration,
    ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("UpdateMember");
    string cs = configuration.GetConnectionString("LprConnection") ?? "";

    if (!Guid.TryParse(request.RegisteredMemberId, out Guid registeredMemberId))
        return Results.BadRequest("מזהה מנוי לא תקין");

    string fullName = (request.FullName ?? "").Trim();
    string firstName = fullName;
    string lastName = "";
    int spaceIndex = fullName.IndexOf(' ');
    if (spaceIndex > 0)
    {
        firstName = fullName.Substring(0, spaceIndex).Trim();
        lastName = fullName.Substring(spaceIndex + 1).Trim();
    }

    string[] phones = (request.PhoneNumber ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    string phone1 = phones.Length > 0 ? phones[0] : "";
    string phone2 = phones.Length > 1 ? phones[1] : "";

    using SqlConnection connection = new(cs);
    await connection.OpenAsync();
    using SqlTransaction tran = connection.BeginTransaction();

    try
    {
        Guid visitorId;
        using (var getVisCmd = new SqlCommand(@"
            SELECT av.VisitorId
            FROM RegisteredMembers rm
            JOIN AuthorizedVisitors av ON av.AuthorizedVisitorId = rm.AuthorizedVisitorId
            WHERE rm.RegisteredMemberId = @RegisteredMemberId", connection, tran))
        {
            getVisCmd.Parameters.AddWithValue("@RegisteredMemberId", registeredMemberId);
            var res = await getVisCmd.ExecuteScalarAsync();
            if (res == null || res == DBNull.Value)
                return Results.NotFound("המנוי לא נמצא");
            visitorId = (Guid)res;
        }

        if (Guid.TryParse(request.DepartmentId, out Guid departmentId))
        {
            using var updateRmCmd = new SqlCommand(@"
                UPDATE RegisteredMembers
                SET DepartmentId = @DepartmentId
                WHERE RegisteredMemberId = @RegisteredMemberId", connection, tran);

            updateRmCmd.Parameters.AddWithValue("@DepartmentId", departmentId);
            updateRmCmd.Parameters.AddWithValue("@RegisteredMemberId", registeredMemberId);
            await updateRmCmd.ExecuteNonQueryAsync();
        }

        using (var updateVisCmd = new SqlCommand(@"
            UPDATE Visitors
            SET Name = @Name,
                LastName = @LastName,
                IdNumber = @IdNumber,
                PhoneNumber1 = @Phone1,
                PhoneNumber2 = @Phone2
            WHERE VisitorId = @VisitorId", connection, tran))
        {
            updateVisCmd.Parameters.AddWithValue("@Name", firstName);
            updateVisCmd.Parameters.AddWithValue("@LastName", lastName);
            updateVisCmd.Parameters.AddWithValue("@IdNumber", (request.IdNumber ?? "").Trim());
            updateVisCmd.Parameters.AddWithValue("@Phone1", phone1);
            updateVisCmd.Parameters.AddWithValue("@Phone2", phone2);
            updateVisCmd.Parameters.AddWithValue("@VisitorId", visitorId);
            await updateVisCmd.ExecuteNonQueryAsync();
        }

        DateTime? endDate = null;
        if (DateTime.TryParse(request.MembershipEndDate, out DateTime parsedDate))
        {
            endDate = parsedDate.Date.AddDays(1).AddSeconds(-1);
        }

        string[] cars = (request.Cars ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (cars.Length > 0)
        {
            Guid carTypeId = Guid.Parse("9920CEBA-4DA7-4614-B888-8E39210230B7");
            DateTime? startDate = null;

            using (var existingCmd = new SqlCommand(@"
                SELECT TOP 1 CarTypeId, StartDate
                FROM RegisteredCars
                WHERE VisitorId = @VisitorId", connection, tran))
            {
                existingCmd.Parameters.AddWithValue("@VisitorId", visitorId);
                using var r = await existingCmd.ExecuteReaderAsync();
                if (await r.ReadAsync())
                {
                    if (!r.IsDBNull(0)) carTypeId = r.GetGuid(0);
                    if (!r.IsDBNull(1)) startDate = r.GetDateTime(1);
                }
            }

            using (var delCarsCmd = new SqlCommand("DELETE FROM RegisteredCars WHERE VisitorId = @VisitorId", connection, tran))
            {
                delCarsCmd.Parameters.AddWithValue("@VisitorId", visitorId);
                await delCarsCmd.ExecuteNonQueryAsync();
            }

            foreach (string car in cars)
            {
                using var insCarCmd = new SqlCommand(@"
                    INSERT INTO RegisteredCars
                    (
                        CarId, VisitorId, CarNumber, CarTypeId,
                        CreationTime, IsPresent, Active, IsRestrict,
                        UpdateTime, StartDate, EndDate, IsDeleted
                    )
                    VALUES
                    (
                        NEWID(), @VisitorId, @CarNumber, @CarTypeId,
                        GETDATE(), 0, 1, 0,
                        GETDATE(), @StartDate, @EndDate, 0
                    )", connection, tran);

                insCarCmd.Parameters.AddWithValue("@VisitorId", visitorId);
                insCarCmd.Parameters.AddWithValue("@CarNumber", car);
                insCarCmd.Parameters.AddWithValue("@CarTypeId", carTypeId);
                insCarCmd.Parameters.AddWithValue("@StartDate", (object?)startDate ?? DBNull.Value);
                insCarCmd.Parameters.AddWithValue("@EndDate", (object?)endDate ?? DBNull.Value);
                await insCarCmd.ExecuteNonQueryAsync();
            }
        }
        else if (endDate.HasValue)
        {
            using var updateDateCmd = new SqlCommand(@"
                UPDATE RegisteredCars
                SET EndDate = @EndDate, UpdateTime = GETDATE()
                WHERE VisitorId = @VisitorId", connection, tran);

            updateDateCmd.Parameters.AddWithValue("@EndDate", endDate.Value);
            updateDateCmd.Parameters.AddWithValue("@VisitorId", visitorId);
            await updateDateCmd.ExecuteNonQueryAsync();
        }

        await tran.CommitAsync();
        return Results.Ok("המנוי עודכן בהצלחה");
    }
    catch (Exception ex)
    {
        await tran.RollbackAsync();
        logger.LogError(ex, "Failed to update LPR member {Id}", request.RegisteredMemberId);
        return Results.Problem("שגיאה בעדכון הנתונים: " + ex.Message);
    }
});

app.MapPost("/delete-member", async (
    DeleteLprMemberRequest request,
    IConfiguration configuration,
    ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("DeleteMember");
    string cs = configuration.GetConnectionString("LprConnection") ?? "";

    if (!Guid.TryParse(request.RegisteredMemberId, out Guid registeredMemberId))
        return Results.BadRequest("מזהה מנוי לא תקין");

    try
    {
        using SqlConnection connection = new(cs);
        await connection.OpenAsync();

        using var cmd = new SqlCommand(@"
            UPDATE RegisteredMembers
            SET IsDeleted = 1
            WHERE RegisteredMemberId = @RegisteredMemberId", connection);

        cmd.Parameters.AddWithValue("@RegisteredMemberId", registeredMemberId);
        await cmd.ExecuteNonQueryAsync();

        return Results.Ok("המנוי נמחק בהצלחה");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to delete LPR member {Id}", request.RegisteredMemberId);
        return Results.Problem("שגיאה במחיקת המנוי: " + ex.Message);
    }
});



app.MapGet("/member-movements", async (string registeredMemberId, IConfiguration configuration, ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("MemberMovements");
    string cs = configuration.GetConnectionString("LprConnection") ?? "";

    if (!Guid.TryParse(registeredMemberId, out Guid memberId))
        return Results.BadRequest("מזהה מנוי לא תקין");

    const string sql = @"
        SELECT DISTINCT TOP 10
            t.StartTime,
            CONVERT(varchar(16), t.StartTime, 103) + ' ' + CONVERT(varchar(5), t.StartTime, 108) AS MovementTime,
            sp.PathName +
                CASE
                    WHEN sp.PathName IN ('EN21', 'EN22') THEN N' (כניסה)'
                    WHEN sp.PathName = 'EN31' THEN N' (VIP פנימי)'
                    WHEN sp.PathName IN ('EX41', 'EX42') THEN N' (יציאה)'
                    ELSE N''
                END AS GateName,
            CAST(rcAll.CarNumber AS varchar(20)) AS CarNumber
        FROM RegisteredMembers rm
        JOIN AuthorizedVisitors av
            ON av.AuthorizedVisitorId = rm.AuthorizedVisitorId
        JOIN RegisteredCars rcMember
            ON rcMember.VisitorId = av.VisitorId
        JOIN RegisteredCars rcAll
            ON rcAll.CarNumber = rcMember.CarNumber
        JOIN CarMovementTransactions t
            ON t.CarId = rcAll.CarId
        JOIN SitePaths sp
            ON sp.PathId = t.PathId
        WHERE rm.RegisteredMemberId = @RegisteredMemberId
          AND t.StartTime IS NOT NULL
          AND sp.PathName IN ('EN21', 'EN22', 'EN31', 'EX41', 'EX42')
        ORDER BY t.StartTime DESC";

    List<object> list = new();

    try
    {
        using SqlConnection connection = new(cs);
        await connection.OpenAsync();

        using SqlCommand command = new(sql, connection);
        command.Parameters.AddWithValue("@RegisteredMemberId", memberId);

        using SqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new
            {
                movementTime = reader.IsDBNull(1) ? "" : reader.GetString(1),
                gateName = reader.IsDBNull(2) ? "" : reader.GetString(2),
                carNumber = reader.IsDBNull(3) ? "" : reader.GetString(3)
            });
        }

        return Results.Json(list);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to load movements for member {Id}", registeredMemberId);
        return Results.Problem("שגיאה בטעינת היסטוריית מעברים: " + ex.Message);
    }
});




app.Run();

record MemberRequest(string FullName, string TZ, string CarNumber, string? PhoneNumber = null, string? DepartmentId = null, string? EndDate = null);
record UpdateLprMemberRequest(
    string RegisteredMemberId,
    string FullName,
    string IdNumber,
    string PhoneNumber,
    string Cars,
    string DepartmentId,
    string MembershipEndDate);
record DeleteLprMemberRequest(string RegisteredMemberId);
