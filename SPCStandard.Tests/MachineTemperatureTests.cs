using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public partial class SpcIntegrationTests
{
    private Task EditTemperatures(decimal[] enabled, decimal[]? added = null) => InScope(async sp =>
    {
        var nest = await sp.GetRequiredService<SpcDbContext>().TestNests.SingleAsync(x => x.MachineId == 1);
        await sp.GetRequiredService<AssetService>().SaveTestNestAsync(1, nest.Id, nest.Name, true, enabled, added ?? [], "engineer"); return true;
    });
    [Fact] public async Task AddNewTemperatureThenDisableWithoutAffectingOtherMachines()
    {
        await ConfigureTemperatures("25,50");
        await EditTemperatures([25,50], [85,-40,37.5m]);
        Assert.Equal(new[] {-40m,25m,37.5m,50m,85m}, (await State()).Temperatures.Where(x => x.IsEnabled).Select(x => x.Temperature));
        await EditTemperatures([25]);
        Assert.False((await State()).Temperatures.Single(x => x.Temperature == 85).IsEnabled);
        Assert.Single((await State("机台2")).Temperatures);
        await SubmitTemperature("25",25); await SubmitTemperature("disabled50",50,9);
        Assert.Equal(SpcStatus.Pass,(await State()).Status);
    }
    [Fact] public async Task AllTemperaturesDisabledIsExemptAndReenableUsesUnexpiredResults()
    {
        await ConfigureTemperatures("25,50"); await SubmitTemperature("25",25); await SubmitTemperature("50",50);
        var expiry=(await State()).ExpireAt;
        await EditTemperatures([]); Assert.Equal(SpcStatus.Exempt,(await State()).Status); Assert.Null((await State()).ExpireAt);
        clock.Now=clock.Now.AddMinutes(5); await EditTemperatures([25,50]);
        Assert.Equal(SpcStatus.Pass,(await State()).Status); Assert.Equal(expiry,(await State()).ExpireAt);
        await EditTemperatures([]); clock.Now=clock.Now.AddHours(2); await EditTemperatures([25,50]);
        Assert.Equal(SpcStatus.Expired,(await State()).Status);
    }
    [Fact] public async Task CreateMachineAcceptsExtendedTemperaturesWithoutSharedDictionary()
    {
        await InScope(async sp =>
        {
            var assets=sp.GetRequiredService<AssetService>(); var db=sp.GetRequiredService<SpcDbContext>();
            await assets.CreateAsync("Machine","新机台",1,"产线","engineer",[25,50,70,85]);
            var machine=await db.Machines.Include(x=>x.Temperatures).SingleAsync(x=>x.Name=="新机台");
            Assert.Equal(4,machine.Temperatures.Count);
            await assets.EditMachineAsync(machine.Id,"修改机台",1,"修改产线",false,[25,85],[100],"engineer");
            Assert.False(machine.IsActive); Assert.Equal("修改产线",machine.LineName);
            Assert.Equal(5,machine.Temperatures.Count); Assert.False(machine.Temperatures.Single(x=>x.Temperature==50).IsEnabled);
            return true;
        });
    }
    [Fact] public async Task DuplicateAndInvalidTemperaturesAreRejected()
    {
        await Assert.ThrowsAsync<BusinessException>(()=>EditTemperatures([25,25.0m]));
        await Assert.ThrowsAsync<BusinessException>(()=>EditTemperatures([-274]));
    }
    [Fact] public async Task EditingOnlyParametersDoesNotConsumeFreshRound()
    {
        await ConfigureTemperatures("25,50"); await SubmitTemperature("first25",25); await SubmitTemperature("first50",50);
        clock.Now=clock.Now.AddMinutes(10); await SubmitTemperature("new25",25); await EditTemperatures([25,50]);
        clock.Now=clock.Now.AddMinutes(10); await SubmitTemperature("new50",50);
        Assert.Equal(clock.Now.UtcDateTime.AddHours(1),(await State()).ExpireAt);
    }
}
public class SelectedTemperatureImportTests
{
    [Fact] public void DropdownTemperatureSupportsSingleTemperatureFileAndRejectsMismatch()
    {
        var input=FileImportService.Parse([["PartName","电流"],["件","1"]],"机台","key",85,"LeftA");
        Assert.Equal(85,input.StandardParts.Single().Temperature);
        Assert.Throws<BusinessException>(()=>FileImportService.Parse([["PartName","Temperature","电流"],["件","50","1"]],"机台","key",85));
        Assert.Throws<BusinessException>(()=>FileImportService.Parse([["PartName","ConditionName","电流"],["件","PreBITest-50C","1"]],"机台","key"));
    }
}
