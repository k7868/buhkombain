namespace BK;

/// <summary>
/// Ручная правка счёта. Бухгалтер иногда видит в реестре то, чего не видит программа:
/// не ту сумму, не тот статус оплаты, пометку «оплатили наличными». Такую правку
/// нельзя делать молча — каждая изменённая клетка попадает в журнал с автором и временем.
/// </summary>
public sealed record InvoiceEdit(
    long Id,
    string Number,
    string? Date,
    string Client,
    string Manager,
    long Cents,
    long PayCents,
    long DebtCents,
    string PayStatus,
    string Comment);

public static class InvoiceEditor
{
    /// <summary>Долг считаем сами, если бухгалтер оставил клетку пустой.</summary>
    public const long AutoDebt = -1;

    public static InvoiceEdit? Load(Db db, long id)
    {
        var rows = db.Query("""
            SELECT i.id, i.number, i.inv_date, IFNULL(c.name,'') AS client, IFNULL(i.manager,'') AS manager,
                   COALESCE(i.amount_cents,0) AS amt, COALESCE(i.pay_cents,0) AS pay,
                   COALESCE(i.debt_cents,0) AS debt, IFNULL(i.pay_status,'') AS status,
                   IFNULL(i.comment,'') AS comment
            FROM invoice i LEFT JOIN counterparty c ON c.id = i.counterparty_id
            WHERE i.id = $id;
            """, ("$id", id));

        if (rows.Count == 0) return null;
        var r = rows[0];
        return new InvoiceEdit(
            Convert.ToInt64(r["id"]),
            r["number"]?.ToString() ?? "",
            r["inv_date"] as string,
            r["client"]?.ToString() ?? "",
            r["manager"]?.ToString() ?? "",
            Convert.ToInt64(r["amt"]),
            Convert.ToInt64(r["pay"]),
            Convert.ToInt64(r["debt"]),
            r["status"]?.ToString() ?? "",
            r["comment"]?.ToString() ?? "");
    }

    /// <summary>
    /// Сохраняет правку и возвращает список того, что реально изменилось — по-человечески,
    /// чтобы интерфейс мог показать «изменено: сумма, оплата», а не «сохранено».
    /// </summary>
    public static List<string> Save(Db db, Storage store, InvoiceEdit before, long cents, long pay,
        long debt, string payStatus, string comment, string manager)
    {
        if (cents < 0) throw new ArgumentException("сумма не может быть отрицательной");
        if (pay < 0) throw new ArgumentException("оплата не может быть отрицательной");
        if (pay > cents) pay = cents;                       // переплату в реестре не держим
        if (debt == AutoDebt) debt = Math.Max(0, cents - pay);
        if (debt < 0) debt = 0;

        var changes = new List<string>();

        void Diff(string field, string title, object? was, object? now, bool money = false)
        {
            var a = money ? Money.Fmt(Convert.ToInt64(was ?? 0)) : (was?.ToString() ?? "");
            var b = money ? Money.Fmt(Convert.ToInt64(now ?? 0)) : (now?.ToString() ?? "");
            if (a == b) return;
            changes.Add(title);
            store.Audit("счёт", before.Id, field, a, b);
        }

        Diff("сумма", "сумма", before.Cents, cents, true);
        Diff("оплачено", "оплата", before.PayCents, pay, true);
        Diff("долг", "долг", before.DebtCents, debt, true);
        Diff("статус", "статус оплаты", before.PayStatus, payStatus.Trim());
        Diff("менеджер", "менеджер", before.Manager, manager.Trim());
        Diff("комментарий", "примечание", before.Comment, comment.Trim());

        if (changes.Count == 0) return changes;

        db.Exec("""
            UPDATE invoice SET amount_cents=$a, pay_cents=$p, debt_cents=$d, pay_status=$s,
                   comment=$c, manager=$m, updated_at=$at
            WHERE id=$id;
            """,
            ("$a", cents), ("$p", pay), ("$d", debt), ("$s", payStatus.Trim()), ("$c", comment.Trim()),
            ("$m", manager.Trim()), ("$at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), ("$id", before.Id));

        return changes;
    }

    /// <summary>Что уже правили руками — чтобы бухгалтер видел свои следы, а не только результат.</summary>
    public static List<string> History(Db db, long id, int limit = 12) =>
        db.Query("""
            SELECT at, actor, field, old_value, new_value FROM audit
            WHERE entity='счёт' AND entity_id=$id ORDER BY id DESC LIMIT $l;
            """, ("$id", id), ("$l", limit))
          .Select(r =>
          {
              var at = (r["at"]?.ToString() ?? "");
              if (at.Length >= 16) at = at[5..16];                     // 12-03 18:40
              var actor = r["actor"]?.ToString() ?? "";
              var field = r["field"]?.ToString() ?? "";
              var was = r["old_value"]?.ToString() ?? "";
              var now = r["new_value"]?.ToString() ?? "";
              return $"{at} · {actor} · {field}: {was} → {now}";
          })
          .ToList();
}
