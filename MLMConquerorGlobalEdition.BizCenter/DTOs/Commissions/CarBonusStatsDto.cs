namespace MLMConquerorGlobalEdition.BizCenter.DTOs.Commissions;

public class CarBonusStatsDto
{
    public decimal TotalPoints     { get; set; }
    public decimal EligiblePoints  { get; set; }
    public int     ProgressPercent { get; set; }
    public int     TeamPointsTarget { get; set; }
    public string  MonthLabel      { get; set; } = string.Empty;

    public DateTime Month                { get; set; }
    public DateTime FirstMonth           { get; set; }
    public bool     IsCurrent            { get; set; }
    public int      PersonalPoints       { get; set; }
    public int      PersonalPointsTarget { get; set; }
    public bool     Qualified            { get; set; }
    public bool     Calculated           { get; set; }
    public decimal  PaidAmount           { get; set; }
}
