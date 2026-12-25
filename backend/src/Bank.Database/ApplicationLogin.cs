using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Bank.Database;

/// <summary>
/// Creates the login the API connects with and puts it in the <c>fingen_app</c> role (V018), so the API never needs
/// the administrator's password. Run by the migrator after the scripts, with the migrator's own (administrator)
/// connection.
/// </summary>
/// <remarks>
/// Safe to run on every deployment: an existing login gets the configured password again, which is also how the
/// password is changed. The login is a server login because the API reaches the database with SQL authentication.
/// </remarks>
public static partial class ApplicationLogin
{
    public const string Role = "fingen_app";

    // CREATE LOGIN takes no parameters, so the name ends up in the statement. QUOTENAME guards it in the database;
    // this check keeps anything unusual from getting that far.
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{2,63}$")]
    private static partial Regex ValidName();

    public static void Ensure(string connectionString, string name, string password)
    {
        if (!ValidName().IsMatch(name))
            throw new ArgumentException("The application login name must be 3 to 64 letters, digits or underscores, starting with a letter.", nameof(name));
        // QUOTENAME accepts at most 128 characters; SQL Server's policy wants at least 8.
        if (password.Length is < 12 or > 128)
            throw new ArgumentException("The application login password must be 12 to 128 characters long.", nameof(password));

        const string sql = """
            DECLARE @sql NVARCHAR(MAX);

            IF SUSER_ID(@Name) IS NULL
                SET @sql = N'CREATE LOGIN ' + QUOTENAME(@Name) + N' WITH PASSWORD = ' + QUOTENAME(@Password, N'''')
                         + N', CHECK_POLICY = ON, DEFAULT_DATABASE = ' + QUOTENAME(DB_NAME());
            ELSE
                SET @sql = N'ALTER LOGIN ' + QUOTENAME(@Name) + N' WITH PASSWORD = ' + QUOTENAME(@Password, N'''');
            EXEC sys.sp_executesql @sql;

            -- A database restored from elsewhere may still have the user, tied to a login that no longer exists.
            IF USER_ID(@Name) IS NULL
                SET @sql = N'CREATE USER ' + QUOTENAME(@Name) + N' FOR LOGIN ' + QUOTENAME(@Name);
            ELSE
                SET @sql = N'ALTER USER ' + QUOTENAME(@Name) + N' WITH LOGIN = ' + QUOTENAME(@Name);
            EXEC sys.sp_executesql @sql;

            IF IS_ROLEMEMBER(@Role, @Name) = 0
            BEGIN
                SET @sql = N'ALTER ROLE ' + QUOTENAME(@Role) + N' ADD MEMBER ' + QUOTENAME(@Name);
                EXEC sys.sp_executesql @sql;
            END
            """;

        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add(new SqlParameter("@Name", System.Data.SqlDbType.NVarChar, 128) { Value = name });
        command.Parameters.Add(new SqlParameter("@Password", System.Data.SqlDbType.NVarChar, 128) { Value = password });
        command.Parameters.Add(new SqlParameter("@Role", System.Data.SqlDbType.NVarChar, 128) { Value = Role });
        command.ExecuteNonQuery();
    }
}
