namespace SaseAccessManager.Helper
{
    /// <summary>Datas e dias contados no fuso de Brasília (as datas são gravadas em UTC).</summary>
    public static class BrasiliaTime
    {
        private static readonly TimeZoneInfo Zone =
            TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time");

        public static DateTime ToBrasilia(DateTime utc) =>
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

        public static DateOnly Today(DateTime nowUtc) => DateOnly.FromDateTime(ToBrasilia(nowUtc));

        /// <summary>Diferença em dias de calendário de Brasília entre hoje e a expiração (pode ser negativa).</summary>
        public static int DiasRestantes(DateTime expiracaoUtc, DateTime nowUtc) =>
            Today(expiracaoUtc).DayNumber - Today(nowUtc).DayNumber;

        public static string Format(DateTime utc) => ToBrasilia(utc).ToString("dd/MM/yyyy");
    }
}
