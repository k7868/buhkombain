namespace BK;

/// <summary>
/// Обезличенная копия внутренней базы: имена контрагентов и менеджеров заменяются
/// на «Компания N» и «Сотрудник N», ИНН, комментарии и журнал правок вычищаются.
/// Суммы, даты и связи сохраняются — отчёты и сверка на копии работают как обычно.
/// </summary>
public static class DbAnonymizer
{
    public static string Run(string sourceDb, string targetDb)
    {
        if (!File.Exists(sourceDb)) throw new FileNotFoundException("база не найдена", sourceDb);

        var folder = Path.GetDirectoryName(targetDb);
        if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
        File.Copy(sourceDb, targetDb, true);

        using var db = new Db(targetDb);

        // Имена: сначала запоминаем порядок, чтобы нумерация была стабильной.
        var partners = db.Query("SELECT id, name FROM counterparty ORDER BY name;");
        var companies = 0;
        for (var i = 0; i < partners.Count; i++)
        {
            db.Exec("UPDATE counterparty SET name=$name, inn=NULL WHERE id=$id;",
                ("$name", $"Компания {i + 1}"), ("$id", partners[i]["id"]));
            companies++;
        }

        var managers = db.Query("SELECT id, name FROM manager ORDER BY name;");
        var people = 0;
        for (var i = 0; i < managers.Count; i++)
        {
            db.Exec("UPDATE manager SET name=$name WHERE id=$id;",
                ("$name", $"Сотрудник {i + 1}"), ("$id", managers[i]["id"]));
            people++;
        }

        // Менеджер хранится ещё и в счёте текстом — подчищаем там же.
        var inInvoices = db.Query("SELECT DISTINCT manager AS name FROM invoice WHERE IFNULL(manager,'') <> '';");
        for (var i = 0; i < inInvoices.Count; i++)
            db.Exec("UPDATE invoice SET manager=$new WHERE manager=$old;",
                ("$new", $"Сотрудник {i + 1 + people}"), ("$old", inInvoices[i]["name"]));

        var buyers = db.Query("SELECT DISTINCT buyer AS name FROM shipment WHERE IFNULL(buyer,'') <> '';");
        for (var i = 0; i < buyers.Count; i++)
            db.Exec("UPDATE shipment SET buyer=$new WHERE buyer=$old;",
                ("$new", $"Компания {i + 1 + companies}"), ("$old", buyers[i]["name"]));

        db.Exec("UPDATE invoice SET comment='' WHERE IFNULL(comment,'') <> '';");
        db.Exec("UPDATE audit SET actor='обезличено', old_value=NULL, new_value=NULL;");
        db.Exec("UPDATE account SET display='пользователь', login=login || '_demo';");
        db.Exec("DELETE FROM import_file;");

        return $"копия базы: компаний {companies}, людей {people}, " +
               $"комментарии и журнал вычищены, суммы и связи на месте";
    }
}
