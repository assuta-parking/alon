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
        endDate = parsedEnd.Year >= 9999
            ? new DateTime(9999, 12, 31, 23, 59, 59)
            : parsedEnd.Date.AddDays(1).AddSeconds(-1);
    }

    using SqlConnection connection = new(cs);
    await connection.OpenAsync();
    using SqlTransaction tran = connection.BeginTransaction();

    try
    {
        Guid singleAccessAuthId = Guid.NewGuid();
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

        Guid? singleAccessRestrictionId = null;
        using (var restCmd = new SqlCommand(@"
            SELECT TOP 1 SingleAccessRestrictionId
            FROM SingleAccessAuthorizations
            WHERE SingleAccessRestrictionId IS NOT NULL", connection, tran))
        {
            var restRes = await restCmd.ExecuteScalarAsync();
            if (restRes != null && restRes != DBNull.Value)
                singleAccessRestrictionId = (Guid)restRes;
        }

        using (var saaCmd = new SqlCommand(@"
            INSERT INTO SingleAccessAuthorizations
            (
                SingleAccessAuthorizationId, StartTime, EndTime,
                IsTimeLimited, IsAuthorized, SingleAccessRestrictionId,
                IsRestricted, IsLimitValidityAlways, IsParentInheritance, StayHours
            )
            VALUES
            (
                @SaaId, GETDATE(), @EndDate,
                1, 1, @RestrictionId,
                1, 0, 0, 0
            )", connection, tran))
        {
            saaCmd.Parameters.AddWithValue("@SaaId", singleAccessAuthId);
            saaCmd.Parameters.AddWithValue("@EndDate", endDate);
            saaCmd.Parameters.AddWithValue("@RestrictionId", (object?)singleAccessRestrictionId ?? DBNull.Value);
            await saaCmd.ExecuteNonQueryAsync();
        }



        Guid siteId = Guid.Parse("7BE2063D-D1B2-4FA9-B29A-3A391B43B946");

        using (var visCmd = new SqlCommand(@"
            INSERT INTO Visitors (VisitorId, VisitorTypeId, SiteId, Name, LastName, IdNumber, PhoneNumber1, IsAnonymousVisitor, IsSiteVisitor, Active)
            VALUES (@VisitorId, @VisitorTypeId, @SiteId, @Name, @LastName, @IdNumber, @Phone1, 0, 1, 1)", connection, tran))
        {
            visCmd.Parameters.AddWithValue("@VisitorId", visitorId);
            visCmd.Parameters.AddWithValue("@VisitorTypeId", visitorTypeId);
            visCmd.Parameters.AddWithValue("@SiteId", siteId);
            visCmd.Parameters.AddWithValue("@Name", firstName);
            visCmd.Parameters.AddWithValue("@LastName", lastName);
            visCmd.Parameters.AddWithValue("@IdNumber", (member.TZ ?? "").Trim());
            visCmd.Parameters.AddWithValue("@Phone1", (member.PhoneNumber ?? "").Trim());
            await visCmd.ExecuteNonQueryAsync();
        }


        using (var avCmd = new SqlCommand(@"
            INSERT INTO AuthorizedVisitors (AuthorizedVisitorId, VisitorId, SingleAccessAuthorizationId, ElapsedEntrancesOffset)
            VALUES (@AuthorizedVisitorId, @VisitorId, @SaaId, 0)", connection, tran))
        {
            avCmd.Parameters.AddWithValue("@AuthorizedVisitorId", authorizedVisitorId);
            avCmd.Parameters.AddWithValue("@VisitorId", visitorId);
            avCmd.Parameters.AddWithValue("@SaaId", singleAccessAuthId);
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
                StartDate, EndDate, SingleAccessAuthorizationID, IsDeleted
            )
            VALUES
            (
                NEWID(), @VisitorId, @CarNumber, @CarTypeId,
                GETDATE(), 0, 1, 0,
                GETDATE(), @EndDate, @SaaId, 0
            )", connection, tran))
        {
            carCmd.Parameters.AddWithValue("@VisitorId", visitorId);
            carCmd.Parameters.AddWithValue("@CarNumber", member.CarNumber.Trim());
            carCmd.Parameters.AddWithValue("@CarTypeId", carTypeId);
            carCmd.Parameters.AddWithValue("@EndDate", endDate);
            carCmd.Parameters.AddWithValue("@SaaId", singleAccessAuthId);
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
    string cs = configuration.GetConnectionString("LprConnection") ?? "";

    const string sql = @"
SELECT TOP 250
    rm.RegisteredMemberId,
    rm.DepartmentId,
    v.Name,
    v.LastName,
    v.IdNumber,

    CASE
        WHEN v.PhoneNumber1 IS NOT NULL AND v.PhoneNumber1 <> ''
             AND v.PhoneNumber2 IS NOT NULL AND v.PhoneNumber2 <> ''
        THEN v.PhoneNumber1 + ', ' + v.PhoneNumber2
        WHEN v.PhoneNumber1 IS NOT NULL AND v.PhoneNumber1 <> ''
        THEN v.PhoneNumber1
        ELSE v.PhoneNumber2
    END AS PhoneNumber,

    d.Name AS DepartmentName,

    STRING_AGG(CAST(rc.CarNumber AS varchar(20)), ', ') AS Cars,

    CONVERT(
        varchar(10),
        COALESCE(MIN(saa.EndTime), MIN(rc.EndDate)),
        103
    ) AS MembershipEndDate

FROM RegisteredMembers rm
JOIN Departments d
    ON d.DepartmentId = rm.DepartmentId
JOIN AuthorizedVisitors av
    ON av.AuthorizedVisitorId = rm.AuthorizedVisitorId
JOIN Visitors v
    ON v.VisitorId = av.VisitorId
LEFT JOIN SingleAccessAuthorizations saa
    ON saa.SingleAccessAuthorizationId = av.SingleAccessAuthorizationId
LEFT JOIN RegisteredCars rc
    ON rc.VisitorId = av.VisitorId
    AND rc.IsDeleted = 0
    AND rc.Active = 1

WHERE
    rm.IsDeleted = 0
    AND (
        v.Name LIKE @term
        OR v.LastName LIKE @term
        OR (ISNULL(v.Name, '') + ' ' + ISNULL(v.LastName, '')) LIKE @term
        OR v.IdNumber LIKE @term
OR LTRIM(RTRIM(d.Name)) = @exactTerm
        OR EXISTS (
            SELECT 1
            FROM RegisteredCars rcSearch
            WHERE rcSearch.VisitorId = av.VisitorId
              AND rcSearch.IsDeleted = 0
              AND rcSearch.Active = 1
              AND CAST(rcSearch.CarNumber AS varchar(20)) LIKE @term
        )
    )

GROUP BY
    rm.RegisteredMemberId,
    rm.DepartmentId,
    v.Name,
    v.LastName,
    v.IdNumber,
    CASE
        WHEN v.PhoneNumber1 IS NOT NULL AND v.PhoneNumber1 <> ''
             AND v.PhoneNumber2 IS NOT NULL AND v.PhoneNumber2 <> ''
        THEN v.PhoneNumber1 + ', ' + v.PhoneNumber2
        WHEN v.PhoneNumber1 IS NOT NULL AND v.PhoneNumber1 <> ''
        THEN v.PhoneNumber1
        ELSE v.PhoneNumber2
    END,
    d.Name

HAVING COUNT(rc.CarId) > 0
ORDER BY
    CASE WHEN COALESCE(MIN(saa.EndTime), MIN(rc.EndDate)) IS NULL THEN 1 ELSE 0 END,
    COALESCE(MIN(saa.EndTime), MIN(rc.EndDate)) ASC";

    List<object> results = new();

    try
    {
        using SqlConnection connection = new(cs);
        await connection.OpenAsync();

        using SqlCommand command = new(sql, connection);
        command.Parameters.AddWithValue("@term", "%" + term + "%");
        command.Parameters.AddWithValue("@exactTerm", term.Trim());

        using SqlDataReader reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            results.Add(new
            {
                registeredMemberId = reader.IsDBNull(0) ? null : reader.GetValue(0).ToString(),
                departmentId = reader.IsDBNull(1) ? null : reader.GetValue(1).ToString(),
                name = reader.IsDBNull(2) ? null : reader.GetString(2),
                lastName = reader.IsDBNull(3) ? null : reader.GetString(3),
                idNumber = reader.IsDBNull(4) ? null : reader.GetValue(4).ToString(),
                phoneNumber = reader.IsDBNull(5) ? null : reader.GetString(5),
                departmentName = reader.IsDBNull(6) ? null : reader.GetString(6),
                cars = reader.IsDBNull(7) ? null : reader.GetString(7),
                membershipEndDate = reader.IsDBNull(8) ? null : reader.GetString(8)
            });
        }

        return Results.Json(results);
    }
    catch (SqlException ex)
    {
        logger.LogError(ex, "Failed to search members");
        return Results.Problem("אירעה שגיאה בחיפוש");
    }
});














app.MapGet("/departments", async (IConfiguration configuration) =>
{
    string cs = configuration.GetConnectionString("LprConnection") ?? "";
    List<object> list = new();

    using SqlConnection connection = new(cs);
    await connection.OpenAsync();

    using SqlCommand command = new(@"
        SELECT d.DepartmentId,
               LTRIM(RTRIM(d.Name)) + N' (' + LTRIM(RTRIM(o.OrganizationVisualName)) + N')' AS FullDeptName
        FROM Departments d
        JOIN Organizations o ON o.OrganizationId = d.OrganizationId
        WHERE d.Name IS NOT NULL
          AND LTRIM(RTRIM(d.Name)) <> ''
        ORDER BY o.OrganizationVisualName COLLATE Hebrew_CI_AS ASC,
                 d.Name COLLATE Hebrew_CI_AS ASC", connection);

    using SqlDataReader reader = await command.ExecuteReaderAsync();

    while (await reader.ReadAsync())
    {
        list.Add(new
        {
            departmentId = reader.GetValue(0).ToString(),
            name = reader.GetString(1)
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
        Guid? singleAccessAuthId = null;

        using (var getVisCmd = new SqlCommand(@"
            SELECT av.VisitorId, av.SingleAccessAuthorizationId
            FROM RegisteredMembers rm
            JOIN AuthorizedVisitors av ON av.AuthorizedVisitorId = rm.AuthorizedVisitorId
            WHERE rm.RegisteredMemberId = @RegisteredMemberId", connection, tran))
        {
            getVisCmd.Parameters.AddWithValue("@RegisteredMemberId", registeredMemberId);
            using var r = await getVisCmd.ExecuteReaderAsync();
            if (!await r.ReadAsync())
                return Results.NotFound("המנוי לא נמצא");

            visitorId = r.GetGuid(0);
            if (!r.IsDBNull(1))
                singleAccessAuthId = r.GetGuid(1);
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
            endDate = parsedDate.Year >= 9999
                ? new DateTime(9999, 12, 31, 23, 59, 59)
                : parsedDate.Date.AddDays(1).AddSeconds(-1);
        }

        // סנכרון התאריך בהרשאת הגישה האישית (SingleAccessAuthorizations)
        if (endDate.HasValue && singleAccessAuthId.HasValue)
        {
            using var updateSaaCmd = new SqlCommand(@"
                UPDATE SingleAccessAuthorizations
                SET EndTime = @EndDate
                WHERE SingleAccessAuthorizationId = @SaaId", connection, tran);

            updateSaaCmd.Parameters.AddWithValue("@EndDate", endDate.Value);
            updateSaaCmd.Parameters.AddWithValue("@SaaId", singleAccessAuthId.Value);
            await updateSaaCmd.ExecuteNonQueryAsync();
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
                WHERE VisitorId = @VisitorId AND IsDeleted = 0", connection, tran))
            {
                existingCmd.Parameters.AddWithValue("@VisitorId", visitorId);
                using var r = await existingCmd.ExecuteReaderAsync();
                if (await r.ReadAsync())
                {
                    if (!r.IsDBNull(0)) carTypeId = r.GetGuid(0);
                    if (!r.IsDBNull(1)) startDate = r.GetDateTime(1);
                }
            }

            using (var delCarsCmd = new SqlCommand("DELETE FROM RegisteredCars WHERE VisitorId = @VisitorId AND IsDeleted = 0", connection, tran))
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
                        UpdateTime, StartDate, EndDate, SingleAccessAuthorizationID, IsDeleted
                    )
                    VALUES
                    (
                        NEWID(), @VisitorId, @CarNumber, @CarTypeId,
                        GETDATE(), 0, 1, 0,
                        GETDATE(), @StartDate, @EndDate, @SaaId, 0
                    )", connection, tran);

                insCarCmd.Parameters.AddWithValue("@VisitorId", visitorId);
                insCarCmd.Parameters.AddWithValue("@CarNumber", car);
                insCarCmd.Parameters.AddWithValue("@CarTypeId", carTypeId);
                insCarCmd.Parameters.AddWithValue("@StartDate", (object?)startDate ?? DBNull.Value);
                insCarCmd.Parameters.AddWithValue("@EndDate", (object?)endDate ?? DBNull.Value);
                insCarCmd.Parameters.AddWithValue("@SaaId", (object?)singleAccessAuthId ?? DBNull.Value);
                await insCarCmd.ExecuteNonQueryAsync();
            }
        }
        else if (endDate.HasValue)
        {
            using var updateDateCmd = new SqlCommand(@"
                UPDATE RegisteredCars
                SET EndDate = @EndDate, UpdateTime = GETDATE()
                WHERE VisitorId = @VisitorId AND IsDeleted = 0", connection, tran);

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
            CAST(rcMember.CarNumber AS varchar(20)) AS CarNumber
        FROM RegisteredMembers rm
        JOIN AuthorizedVisitors av ON av.AuthorizedVisitorId = rm.AuthorizedVisitorId
        JOIN RegisteredCars rcMember ON rcMember.VisitorId = av.VisitorId
        JOIN SitePaths sp ON sp.PathName IN ('EN21', 'EN22', 'EN31', 'EX41', 'EX42')
        JOIN CarMovementTransactions t ON t.PathId = sp.PathId
        LEFT JOIN CarMovementImageRecognitions ir ON ir.TransactionId = t.TransactionId
        LEFT JOIN RegisteredCars rcAll ON rcAll.CarId = t.CarId
        WHERE rm.RegisteredMemberId = @RegisteredMemberId
          AND t.StartTime IS NOT NULL
          AND (
              CAST(rcAll.CarNumber AS varchar(20)) = CAST(rcMember.CarNumber AS varchar(20))
              OR ir.RecognizedCarNumber = CAST(rcMember.CarNumber AS varchar(20))
          )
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









app.MapGet("/export-members", async (IConfiguration configuration, ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("ExportMembers");
    string cs = configuration.GetConnectionString("LprConnection") ?? "";

    const string membersSql = @"
SELECT
    rm.RegisteredMemberId,
    v.Name,
    v.LastName,
    v.IdNumber,
    CASE
        WHEN v.PhoneNumber1 IS NOT NULL AND v.PhoneNumber1 <> ''
             AND v.PhoneNumber2 IS NOT NULL AND v.PhoneNumber2 <> ''
        THEN v.PhoneNumber1 + ', ' + v.PhoneNumber2
        WHEN v.PhoneNumber1 IS NOT NULL AND v.PhoneNumber1 <> ''
        THEN v.PhoneNumber1
        ELSE v.PhoneNumber2
    END AS PhoneNumber,
    STRING_AGG(CAST(rc.CarNumber AS varchar(20)), ', ') AS Cars,
    d.Name AS DepartmentName,
    CONVERT(
        varchar(10),
        COALESCE(MIN(saa.EndTime), MIN(rc.EndDate)),
        103
    ) AS MembershipEndDate
FROM RegisteredMembers rm
JOIN Departments d ON d.DepartmentId = rm.DepartmentId
JOIN AuthorizedVisitors av ON av.AuthorizedVisitorId = rm.AuthorizedVisitorId
JOIN Visitors v ON v.VisitorId = av.VisitorId
LEFT JOIN SingleAccessAuthorizations saa ON saa.SingleAccessAuthorizationId = av.SingleAccessAuthorizationId
LEFT JOIN RegisteredCars rc ON rc.VisitorId = av.VisitorId AND rc.IsDeleted = 0 AND rc.Active = 1
WHERE rm.IsDeleted = 0
GROUP BY
    rm.RegisteredMemberId,
    v.Name,
    v.LastName,
    v.IdNumber,
    CASE
        WHEN v.PhoneNumber1 IS NOT NULL AND v.PhoneNumber1 <> ''
             AND v.PhoneNumber2 IS NOT NULL AND v.PhoneNumber2 <> ''
        THEN v.PhoneNumber1 + ', ' + v.PhoneNumber2
        WHEN v.PhoneNumber1 IS NOT NULL AND v.PhoneNumber1 <> ''
        THEN v.PhoneNumber1
        ELSE v.PhoneNumber2
    END,
    d.Name
HAVING COUNT(rc.CarId) > 0
ORDER BY d.Name COLLATE Hebrew_CI_AS ASC, v.Name COLLATE Hebrew_CI_AS ASC";

    const string movementsSql = @"
WITH RankedMovements AS (
    SELECT
        rm.RegisteredMemberId,
        CONVERT(varchar(16), t.StartTime, 103) + ' ' + CONVERT(varchar(5), t.StartTime, 108) AS MovementTime,
        sp.PathName +
            CASE
                WHEN sp.PathName IN ('EN21', 'EN22') THEN N' (כניסה)'
                WHEN sp.PathName = 'EN31' THEN N' (VIP פנימי)'
                WHEN sp.PathName IN ('EX41', 'EX42') THEN N' (יציאה)'
                ELSE N''
            END AS GateName,
        CAST(rcMember.CarNumber AS varchar(20)) AS CarNumber,
        ROW_NUMBER() OVER (PARTITION BY rm.RegisteredMemberId ORDER BY t.StartTime DESC) AS rn
    FROM CarMovementTransactions t
    JOIN SitePaths sp ON sp.PathId = t.PathId AND sp.PathName IN ('EN21', 'EN22', 'EN31', 'EX41', 'EX42')
    JOIN RegisteredCars rcAll ON rcAll.CarId = t.CarId
    JOIN RegisteredCars rcMember ON rcMember.CarNumber = rcAll.CarNumber AND rcMember.IsDeleted = 0
    JOIN AuthorizedVisitors av ON av.VisitorId = rcMember.VisitorId
    JOIN RegisteredMembers rm ON rm.AuthorizedVisitorId = av.AuthorizedVisitorId AND rm.IsDeleted = 0
    WHERE t.StartTime IS NOT NULL
)
SELECT RegisteredMemberId, MovementTime, GateName, CarNumber
FROM RankedMovements
WHERE rn <= 10
ORDER BY RegisteredMemberId, rn";

    try
    {
        using SqlConnection connection = new(cs);
        await connection.OpenAsync();

        var movementsByMember = new Dictionary<string, List<object>>();
        try
        {
            using SqlCommand movCmd = new(movementsSql, connection);
            movCmd.CommandTimeout = 90;
            using SqlDataReader movReader = await movCmd.ExecuteReaderAsync();
            while (await movReader.ReadAsync())
            {
                string mId = movReader.GetValue(0).ToString() ?? "";
                if (!movementsByMember.TryGetValue(mId, out var list))
                {
                    list = new List<object>();
                    movementsByMember[mId] = list;
                }
                list.Add(new
                {
                    movementTime = movReader.IsDBNull(1) ? "" : movReader.GetString(1),
                    gateName = movReader.IsDBNull(2) ? "" : movReader.GetString(2),
                    carNumber = movReader.IsDBNull(3) ? "" : movReader.GetString(3)
                });
            }
        }
        catch (Exception movEx)
        {
            logger.LogWarning(movEx, "Movements query skipped during export");
        }

        List<object> results = new();
        using (SqlCommand command = new(membersSql, connection))
        {
            command.CommandTimeout = 60;
            using SqlDataReader reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                string mId = reader.GetValue(0).ToString() ?? "";
                movementsByMember.TryGetValue(mId, out var memberMovements);

                results.Add(new
                {
                    name = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    lastName = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    idNumber = reader.IsDBNull(3) ? "" : reader.GetValue(3).ToString(),
                    phoneNumber = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    cars = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    departmentName = reader.IsDBNull(6) ? "" : reader.GetString(6),
                    membershipEndDate = reader.IsDBNull(7) ? "" : reader.GetString(7),
                    movementsJson = System.Text.Json.JsonSerializer.Serialize(memberMovements ?? new List<object>())
                });
            }
        }

        return Results.Json(results);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to export members");
        return Results.Problem("שגיאה בייצוא הנתונים: " + ex.Message);
    }
});




// קוד של AI




app.MapPost("/smart-parse-check", async (
    SmartCheckRequest req,
    IConfiguration configuration) =>
{
    string cs = configuration.GetConnectionString("LprConnection") ?? "";
    using SqlConnection connection = new(cs);
    await connection.OpenAsync();

    var conditions = new List<string>();
    using SqlCommand cmd = new();
    cmd.Connection = connection;

    if (!string.IsNullOrWhiteSpace(req.CarNumber))
    {
        conditions.Add(@"EXISTS (
            SELECT 1 FROM RegisteredCars rc
            WHERE rc.VisitorId = av.VisitorId AND rc.IsDeleted = 0 AND rc.Active = 1
              AND REPLACE(CAST(rc.CarNumber AS varchar(20)), '-', '') = @car
        )");
        cmd.Parameters.AddWithValue("@car", req.CarNumber.Replace("-", "").Trim());
    }

    if (!string.IsNullOrWhiteSpace(req.IdNumber))
    {
        conditions.Add("LTRIM(RTRIM(v.IdNumber)) = @tz");
        cmd.Parameters.AddWithValue("@tz", req.IdNumber.Trim());
    }

    if (!string.IsNullOrWhiteSpace(req.FullName) && req.FullName.Length >= 3)
    {
        conditions.Add("(LTRIM(RTRIM(ISNULL(v.Name,'') + ' ' + ISNULL(v.LastName,''))) LIKE @name)");
        cmd.Parameters.AddWithValue("@name", "%" + req.FullName.Trim() + "%");
    }

    if (conditions.Count == 0)
        return Results.Json(new { found = false });

    cmd.CommandText = $@"
        SELECT TOP 5
            rm.RegisteredMemberId,
            rm.DepartmentId,
            v.Name,
            v.LastName,
            v.IdNumber,
            v.PhoneNumber1,
            d.Name AS DepartmentName,
            (SELECT STRING_AGG(CAST(rc2.CarNumber AS varchar(20)), ', ')
             FROM RegisteredCars rc2
             WHERE rc2.VisitorId = av.VisitorId AND rc2.IsDeleted = 0 AND rc2.Active = 1) AS Cars,
            CONVERT(varchar(10), COALESCE(saa.EndTime, (SELECT MIN(EndDate) FROM RegisteredCars WHERE VisitorId = av.VisitorId AND IsDeleted = 0)), 103) AS MembershipEndDate
        FROM RegisteredMembers rm
        JOIN Departments d ON d.DepartmentId = rm.DepartmentId
        JOIN AuthorizedVisitors av ON av.AuthorizedVisitorId = rm.AuthorizedVisitorId
        JOIN Visitors v ON v.VisitorId = av.VisitorId
        LEFT JOIN SingleAccessAuthorizations saa ON saa.SingleAccessAuthorizationId = av.SingleAccessAuthorizationId
        WHERE rm.IsDeleted = 0 AND ({string.Join(" OR ", conditions)})";

    var matches = new List<object>();
    using var reader = await cmd.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        matches.Add(new
        {
            registeredMemberId = reader.GetValue(0).ToString(),
            departmentId = reader.GetValue(1).ToString(),
            name = reader.IsDBNull(2) ? "" : reader.GetString(2),
            lastName = reader.IsDBNull(3) ? "" : reader.GetString(3),
            idNumber = reader.IsDBNull(4) ? "" : reader.GetValue(4).ToString(),
            phoneNumber = reader.IsDBNull(5) ? "" : reader.GetString(5),
            departmentName = reader.IsDBNull(6) ? "" : reader.GetString(6),
            cars = reader.IsDBNull(7) ? "" : reader.GetString(7),
            membershipEndDate = reader.IsDBNull(8) ? "" : reader.GetString(8)
        });
    }

    return Results.Json(new { found = matches.Count > 0, matches });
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



// זה נוסף מהעתקה שלא מחלונית העתקה הרגילה בצאט
record SmartCheckRequest(string? FullName, string? IdNumber, string? CarNumber);




