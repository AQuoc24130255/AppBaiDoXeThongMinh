using AppBaiDoXeThongMinh.database;
using AppBaiDoXeThongMinh.Models;
using AppBaiDoXeThongMinh.Views;

namespace AppBaiDoXeThongMinh;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();

        AppDbContext _db = new AppDbContext();
        
        Application.Run(new FormLogin());
        //Application.Run(new FormCheckOut(_db.Users.Where(t => t.UserName.Equals("guard1")).First().UserId));

    }
}