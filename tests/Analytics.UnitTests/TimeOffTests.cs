namespace Analytics.UnitTests;

public class TimeOffTests
{
    private static ShelfCandidate Candidate(string title, int minutes, double rating = 8.5) =>
        new(new ShelfShow(Guid.NewGuid(), title, null, rating, ["Drama"], minutes / 30, minutes, null, null, false),
            ShowValue.Assess(rating, ["Drama"], null, null, false, ["Drama"]));

    [Fact]
    public void Shows_that_fit_are_listed_best_first_then_longest()
    {
        var fits = TimeOff.Of([Candidate("Good", 300, 7.5), Candidate("Great and short", 240, 9), Candidate("Great and long", 300, 9)], 300).Fits;

        Assert.Equal(["Great and long", "Great and short", "Good"], fits.Select(f => f.Title));
    }

    [Fact]
    public void Shows_as_good_and_as_long_as_each_other_are_listed_by_title_whatever_order_they_came_in()
    {
        var (quarry, ledger, harbour) = (Candidate("Quarry", 300), Candidate("Ledger", 300), Candidate("Harbour", 300));

        var one = TimeOff.Of([quarry, ledger, harbour], 300).Fits;
        var other = TimeOff.Of([ledger, harbour, quarry], 300).Fits;

        Assert.Equal(["Harbour", "Ledger", "Quarry"], one.Select(f => f.Title));
        Assert.Equal(one.Select(f => f.ShowId), other.Select(f => f.ShowId));
    }
}
