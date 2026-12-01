using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.SqlClient;

namespace parking_project.Pages
{
    public class IndexModel : PageModel
    {
        private readonly IConfiguration _configuration;

        public string Message { get; set; } = "";

        public IndexModel(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public async Task OnGetAsync()
        {
            string cs = _configuration.GetConnectionString("DefaultConnection") ?? "";

            try
            {
                SqlConnectionStringBuilder builder =
                    new SqlConnectionStringBuilder(cs);

                builder.ConnectTimeout = 5;
                builder.Encrypt = false;
                builder.TrustServerCertificate = true;

                //Message += "DataSource = " + builder.DataSource;

                await using SqlConnection conn =
                    new SqlConnection(builder.ConnectionString);

                await conn.OpenAsync();

                Message += "<br><br>CONNECTED";
            }
            catch (SqlException ex)
            {
                Message +=
                    "<br><br>SQL Number: " + ex.Number +
                    "<br>State: " + ex.State +
                    "<br>Class: " + ex.Class +
                    "<br><br>" + System.Net.WebUtility.HtmlEncode(ex.Message);
            }
            catch (Exception ex)
            {
                Message +=
                    "<br><br>GENERAL ERROR:<br>" +
                    System.Net.WebUtility.HtmlEncode(ex.Message);
            }
        }
    }
}
