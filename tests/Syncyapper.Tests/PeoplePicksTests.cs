using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class PeoplePicksTests : IDisposable
{
    private readonly TestDb _t = new();

    [Fact]
    public void One_person_is_kept_in_the_menu_itself()
    {
        var picks = _t.Picks();

        Assert.Equal("2", picks.Save([2, 2]));
        Assert.Equal([2ul], _t.Picks().Find("2"));
    }

    [Fact]
    public void Several_people_are_kept_under_a_key_for_a_while()
    {
        var picks = _t.Picks();
        var key = picks.Save([2, 3, 2]);
        var other = picks.Save([4, 5]);

        Assert.NotEqual(key, other);
        Assert.InRange(key.Length, 2, 20);
        Assert.Equal([2ul, 3ul], picks.Find(key));
        _t.Clock.Now = _t.Clock.Now.AddMinutes(_t.Reminder.PickedPeopleMinutes - 1);
        Assert.NotNull(picks.Find(key));
        _t.Clock.Now = _t.Clock.Now.AddMinutes(1);
        Assert.Null(picks.Find(key));
        Assert.Null(picks.Find("mnothere"));
        Assert.Null(_t.Picks().Find(other));
    }

    public void Dispose() => _t.Dispose();
}
