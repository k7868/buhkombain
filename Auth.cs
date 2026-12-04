using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace BK;

public sealed record Account(long Id, string Login, string Display, string Role, bool Active)
{
    public string RoleTitle => Role switch
    {
        "admin" => "полный доступ",
        "viewer" => "только просмотр",
        _ => "бухгалтер"
    };
    public string Title => string.IsNullOrWhiteSpace(Display) ? Login : Display;
}

/// <summary>
/// Учётные записи. Пароль хранится не в открытом виде: соль + PBKDF2-SHA256.
/// Честно про границы: база лежит файлом рядом с программой, и тот, кто этот
/// файл унёс, сможет прочитать сами счета. Пароль закрывает другое — чтобы
/// коллега, подойдя к вашему ноутбуку, не открыл программу и не поменял цифры.
/// </summary>
public static class Auth
{
    private const int Iterations = 120_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static bool HasAccounts(Db db) =>
        db.Num("SELECT COUNT(*) FROM account WHERE is_active=1;") > 0;

    public static List<Account> List(Db db, bool onlyActive = true) =>
        db.Query("""
            SELECT id, login, IFNULL(display,'') AS display, IFNULL(role,'') AS role, is_active
            FROM account
            WHERE ($a = 0 OR is_active = 1)
            ORDER BY is_active DESC, login;
            """, ("$a", onlyActive ? 1 : 0))
        .Select(r => new Account(
            Convert.ToInt64(r["id"]),
            r["login"]?.ToString() ?? "",
            r["display"]?.ToString() ?? "",
            r["role"]?.ToString() ?? "accountant",
            Convert.ToInt64(r["is_active"]) == 1))
        .ToList();

    public static Account? Find(Db db, string login) =>
        List(db, onlyActive: false).FirstOrDefault(a => string.Equals(a.Login, login, StringComparison.OrdinalIgnoreCase));

    public static string Create(Db db, string login, string display, string password, string role = "accountant")
    {
        login = (login ?? "").Trim();
        if (login.Length < 2) throw new ArgumentException("логин короче двух символов");
        if (Find(db, login) is not null) throw new ArgumentException("такой логин уже есть");
        CheckPassword(password);

        var (salt, hash) = Derive(password);
        db.Exec("""
            INSERT INTO account(login, display, role, salt, hash, iter, is_active, created_at)
            VALUES($l, $d, $r, $s, $h, $i, 1, $t);
            """,
            ("$l", login), ("$d", display.Trim()), ("$r", role), ("$s", salt), ("$h", hash),
            ("$i", Iterations), ("$t", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
        return login;
    }

    public static bool Verify(Db db, string login, string password)
    {
        var rows = db.Query("""
            SELECT salt, hash, iter FROM account
            WHERE lower(login) = lower($l) AND is_active = 1;
            """, ("$l", (login ?? "").Trim()));
        if (rows.Count == 0) return false;

        var salt = rows[0]["salt"]?.ToString() ?? "";
        var hash = rows[0]["hash"]?.ToString() ?? "";
        var iter = Convert.ToInt32(rows[0]["iter"] is null ? Iterations : rows[0]["iter"]);

        var candidate = Hash(password ?? "", salt, iter);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(hash));
    }

    public static void ChangePassword(Db db, long id, string password)
    {
        CheckPassword(password);
        var (salt, hash) = Derive(password);
        db.Exec("UPDATE account SET salt=$s, hash=$h, iter=$i WHERE id=$id;",
            ("$s", salt), ("$h", hash), ("$i", Iterations), ("$id", id));
    }

    public static void SetActive(Db db, long id, bool active) =>
        db.Exec("UPDATE account SET is_active=$a WHERE id=$id;", ("$a", active ? 1 : 0), ("$id", id));

    public static void Rename(Db db, long id, string display, string role)
    {
        db.Exec("UPDATE account SET display=$d, role=$r WHERE id=$id;",
            ("$d", (display ?? "").Trim()), ("$r", role), ("$id", id));
    }

    public static void TouchLogin(Db db, long id) =>
        db.Exec("UPDATE account SET last_login=$t WHERE id=$id;",
            ("$t", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), ("$id", id));

    private static void CheckPassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 4)
            throw new ArgumentException("пароль короче четырёх символов");
    }

    private static (string Salt, string Hash) Derive(string password)
    {
        var salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltBytes));
        return (salt, Hash(password, salt, Iterations));
    }

    private static string Hash(string password, string salt, int iterations)
    {
        using var pbkdf2 = new Rfc2898DeriveBytes(password, Convert.FromBase64String(salt), iterations, HashAlgorithmName.SHA256);
        return Convert.ToBase64String(pbkdf2.GetBytes(HashBytes));
    }
}

/// <summary>
/// Экран блокировки. Показывается при старте (если пароль заведён) и после
/// простоя. Закрывает всё окно целиком — ни реестр, ни суммы не видны.
/// </summary>
public sealed class LockScreen : Border
{
    private readonly AppState _state;
    private readonly Action<string> _unlocked;
    private readonly TextBox _password = new() { PasswordChar = '•', Watermark = "пароль", Width = 280 };
    private readonly TextBlock _hint = Ui.Wrap("", 12, Ui.Bad);
    private ComboBox? _accounts;

    public LockScreen(AppState state, string? preselected, Action<string> unlocked)
    {
        _state = state;
        _unlocked = unlocked;

        Background = Ui.Page;
        Padding = new Thickness(0);

        var body = new StackPanel { Spacing = 12, MaxWidth = 380 };

        var accounts = Auth.List(_state.Db);
        if (accounts.Count > 1)
        {
            _accounts = new ComboBox
            {
                Width = 280,
                ItemsSource = accounts.Select(a => a.Login).ToList(),
                SelectedIndex = Math.Max(0, accounts.FindIndex(a => a.Login == preselected))
            };
            body.Children.Add(Ui.Text("кто вы", 12, Ui.Muted));
            body.Children.Add(_accounts);
        }
        else if (accounts.Count == 1)
        {
            body.Children.Add(Ui.Text("пользователь: " + accounts[0].Title, 13, Ui.Muted));
        }

        body.Children.Add(Ui.Text("BuhKombain заблокирован", 20, Ui.Ink, bold: true));
        body.Children.Add(Ui.Wrap("введите пароль, чтобы вернуться к работе", 13));
        body.Children.Add(_password);
        body.Children.Add(_hint);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(Ui.Primary("разблокировать", TryUnlock));
        row.Children.Add(Ui.Ghost("выйти из программы", () => Environment.Exit(0)));
        body.Children.Add(row);

        var centered = new Border
        {
            Background = Ui.Surface,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(28),
            Child = body,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        Child = centered;

        _password.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) TryUnlock();
        };

        _password.AttachedToVisualTree += (_, _) => _password.Focus();
    }

    private void TryUnlock()
    {
        var login = _accounts?.SelectedItem?.ToString()
                    ?? Auth.List(_state.Db).FirstOrDefault()?.Login
                    ?? "";
        var password = _password.Text ?? "";

        if (!Auth.Verify(_state.Db, login, password))
        {
            _hint.Text = "пароль не подошёл";
            _password.Text = "";
            return;
        }

        var account = Auth.Find(_state.Db, login);
        if (account is not null)
        {
            Auth.TouchLogin(_state.Db, account.Id);
            _state.Rename(account.Title);
        }

        _hint.Text = "";
        _unlocked(account?.Title ?? login);
    }
}
