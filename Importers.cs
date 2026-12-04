using System.Globalization;

namespace BK;

public static class OneCImporter
{
    private static readonly string[] Wanted =
    {
        "номер", "дата", "покупатель", "сумма", "состояние", "валюта", "комментарий", "автор"
    };

    public static OneCResult Import(string path)
    {
        foreach (var table in Excel.Read(path))
        {
            var map = ColumnMap.Find(table, Wanted);
            if (map is null) continue;

            var iNumber = map.Index("номер");
            var iDate = map.Index("дата");
            var iBuyer = map.Index("покупатель", "контрагент", "клиент");
            var iSum = map.Index("сумма");
            var iState = map.Index("состояние");
            var iCur = map.Index("валюта");
            var iComment = map.Index("комментарий", "примечание");
            var iAuthor = map.Index("автор", "менеджер");
            if (iNumber < 0 || iSum < 0) continue;

            var rows = new List<ShipmentRow>();
            for (var r = map.HeaderRow + 1; r < table.Rows.Count; r++)
            {
                var number = table.Cell(r, iNumber)?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(number)) continue;

                var sumRaw = table.Cell(r, iSum)?.ToString();
                if (!Money.Parse(sumRaw, out var cents)) continue;

                rows.Add(new ShipmentRow(
                    number!,
                    iDate >= 0 ? Dates.TryIso(table.Cell(r, iDate)) : null,
                    iBuyer >= 0 ? table.Cell(r, iBuyer)?.ToString()?.Trim() ?? "" : "",
                    iState >= 0 ? table.Cell(r, iState)?.ToString()?.Trim() ?? "" : "",
                    cents,
                    iCur >= 0 ? table.Cell(r, iCur)?.ToString()?.Trim() ?? "" : "",
                    iAuthor >= 0 ? table.Cell(r, iAuthor)?.ToString()?.Trim() ?? "" : "",
                    iComment >= 0 ? table.Cell(r, iComment)?.ToString()?.Trim() ?? "" : ""));
            }

            if (rows.Count > 0) return new OneCResult { Sheet = table.Name, Rows = rows };
        }

        throw new InvalidOperationException("в файле не нашлись колонки 1С: номер, дата, сумма");
    }
}

public static class RegistryImporter
{
    private static readonly string[] Wanted =
    {
        "номер", "счета", "номерсчета", "дата", "датасчета", "сумма", "суммасчета", "суммаоплаты",
        "покупатель", "клиент", "клиенты", "контрагент", "менеджер", "оплата", "статусоплаты",
        "долг", "оплачено", "примечание", "комментарий", "комментарии"
    };

    public static RegResult Import(string path, IReadOnlyList<ExtraDef> extras)
    {
        var attempts = new List<string>();
        foreach (var table in Excel.Read(path))
        {
            var map = ColumnMap.Find(table, Wanted.Concat(extras.Select(e => TextNorm.Header(e.Header))).ToArray());
            if (map is null) { attempts.Add($"{table.Name}: нет заголовков"); continue; }

            var iNumber = map.Index("счета", "номер", "номерсчета", "№");
            var iSum = map.Index("суммасчета", "сумма");
            if (iNumber < 0 || iSum < 0) { attempts.Add($"{table.Name}: нет колонок номер/сумма"); continue; }

            var iDate = map.Index("датасчета", "дата");
            var iClient = map.Index("клиенты", "покупатель", "клиент", "контрагент");
            var iManager = map.Index("менеджер");
            var iPay = map.Index("оплата", "статусоплаты", "статус");
            var iDebt = map.Index("долг", "задолженность");
            var iPaid = map.Index("суммаоплаты", "оплачено", "оплатасумма");
            var iComment = map.Index("примечание", "комментарии", "комментарий");

            var extraCols = extras
                .Select(e => (Def: e, Index: map.Index(e.Header)))
                .Where(x => x.Index >= 0)
                .ToList();

            var rows = new List<InvoiceRow>();
            for (var r = map.HeaderRow + 1; r < table.Rows.Count; r++)
            {
                var number = table.Cell(r, iNumber)?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(number)) continue;

                var sumRaw = table.Cell(r, iSum)?.ToString();
                if (!Money.Parse(sumRaw, out var cents)) continue;

                long paid = 0, debt = 0;
                var paidOk = iPaid >= 0 && Money.Parse(table.Cell(r, iPaid)?.ToString(), out paid);
                var debtOk = iDebt >= 0 && Money.Parse(table.Cell(r, iDebt)?.ToString(), out debt);

                // В реестре колонка «долг» заполняется вручную и часто пустует, особенно у счетов
                // с нулевой оплатой. Тогда долг считаем арифметически, иначе итоги по главной
                // (сумма ≠ оплачено + долг) не сходятся и бухгалтер видит дыру в деньгах.
                if (!debtOk && cents > paid) debt = cents - paid;

                var comment = iComment >= 0 ? table.Cell(r, iComment)?.ToString()?.Trim() ?? "" : "";
                var notes = map.Index("комментарии");
                if (notes >= 0 && notes != iComment)
                {
                    var more = table.Cell(r, notes)?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(more)) comment = string.IsNullOrWhiteSpace(comment) ? more! : comment + " · " + more;
                }

                var extraRaw = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (def, index) in extraCols)
                {
                    var raw = table.Cell(r, index)?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(raw)) extraRaw[def.Code] = raw!;
                }

                rows.Add(new InvoiceRow(
                    number!,
                    iDate >= 0 ? Dates.TryIso(table.Cell(r, iDate)) : null,
                    iClient >= 0 ? table.Cell(r, iClient)?.ToString()?.Trim() ?? "" : "",
                    iManager >= 0 ? table.Cell(r, iManager)?.ToString()?.Trim() ?? "" : "",
                    cents, paid, debt,
                    iPay >= 0 ? table.Cell(r, iPay)?.ToString()?.Trim() ?? "" : "",
                    comment,
                    extraRaw));
            }

            if (rows.Count > 0) return new RegResult { Sheet = table.Name, Rows = rows };
            attempts.Add($"{table.Name}: строк с номером и суммой нет");
        }

        throw new InvalidOperationException("не нашёл лист реестра. Проверено: " + string.Join("; ", attempts.Take(6)));
    }
}
