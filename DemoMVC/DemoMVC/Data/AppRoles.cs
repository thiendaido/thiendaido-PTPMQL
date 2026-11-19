namespace DemoMVC.Data;

public static class AppRoles
{
    public const string Admin = "Admin";
    public const string GiangVien = "GiangVien";
    public const string NhanVien = "NhanVien";
    public const string SinhVien = "SinhVien";

    public static IReadOnlyList<string> All { get; } =
        [Admin, GiangVien, NhanVien, SinhVien];
}
