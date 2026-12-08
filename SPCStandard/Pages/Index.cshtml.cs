using SPCStandard.Services;

namespace SPCStandard.Pages;

public class IndexModel(MachineSpcService states) : AppPageModel
{
    public List<MachineStatusView> Rows { get; set; } = [];
    public async Task OnGetAsync() => Rows = await states.GetAsync();
}
