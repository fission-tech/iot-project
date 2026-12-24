using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentModbus;
using IoT.Contracts;

static class LabServer
{
    public static async Task Run(string[] args)
    {
        var builder=WebApplication.CreateBuilder(args);
        builder.WebHost.UseUrls("http://0.0.0.0:8080");
        var app=builder.Build();
        var path=Path.GetFullPath(Environment.GetEnvironmentVariable("LAB_STATE") ?? "state/lab");
        Directory.CreateDirectory(path);
        var file=Path.Combine(path,"settings.json");
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented=true };
        var models=LabFleet.Devices.Select(d=>new LabFleet.Model(d)).ToArray();
        var saved=File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string,LabFleet.Settings>>(File.ReadAllText(file),json)
            ?? throw new InvalidDataException("Invalid simulator settings.") : new();
        foreach(var m in models)
        {
            m.Control=saved.GetValueOrDefault(m.Device.Id,new());
            m.Control.Validate(m.Device.Id);
        }
        void Save()
        {
            File.WriteAllText(file+".tmp",JsonSerializer.Serialize(models.ToDictionary(m=>m.Device.Id,m=>m.Control),json));
            File.Move(file+".tmp",file,true);
        }
        Save();
        File.AppendAllText(Path.Combine(path,"truth.jsonl"),JsonSerializer.Serialize(new {
            time=DateTimeOffset.UtcNow,action="startup",settings=models.ToDictionary(m=>m.Device.Id,m=>m.Control)
        })+"\n");
        using var server=new ModbusTcpServer();
        var online=new HashSet<byte>();
        DateTimeOffset observed=DateTimeOffset.UtcNow;
        void Update()
        {
            lock(server.Lock)
            {
                LabFleet.Advance(models,DateTime.UtcNow);
                foreach(var m in models)
                {
                    var unit=m.Device.UnitId;
                    if(m.Control.Scenario=="offline") { if(online.Remove(unit)) server.RemoveUnit(unit); }
                    else { if(online.Add(unit)) server.AddUnit(unit); m.Write(server); }
                }
                observed=DateTimeOffset.UtcNow;
            }
        }
        Update();
        server.Start(new IPEndPoint(IPAddress.Any,1502));
        app.Use(async (context,next)=>
        {
            if(context.Request.Method!="GET" && context.Request.Headers.Origin is { Count: >0 } origin &&
                origin.ToString()!=$"{context.Request.Scheme}://{context.Request.Host}") { context.Response.StatusCode=403; return; }
            await next();
        });
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapGet("/api/simulation",()=>
        {
            lock(server.Lock) return models.Select(m=>new {
                id=m.Device.Id,unit=m.Device.UnitId,settings=m.Control,step=m.Step,observedUtc=observed,
                scenarios=LabFleet.Scenarios(m.Device.Id),
                metrics=m.Device.Metrics.Select((d,i)=>new { d.Name,d.Unit,d.Address,d.Register,d.Scale,value=m.Values[i] })
            }).ToArray();
        });
        app.MapPut("/api/simulation/{id}",(string id,LabFleet.Settings input)=>
        {
            var model=models.FirstOrDefault(m=>m.Device.Id==id);
            if(model is null) return Results.NotFound();
            try { input.Validate(id); } catch(ArgumentException e) { return Results.BadRequest(new {error=e.Message}); }
            lock(server.Lock)
            {
                var previous=model.Control;
                model.Control=input;
                try { Save(); } catch { model.Control=previous; throw; }
                File.AppendAllText(Path.Combine(path,"truth.jsonl"),
                    JsonSerializer.Serialize(new {time=DateTimeOffset.UtcNow,device=id,step=model.Step,settings=input})+"\n");
            }
            return Results.Ok();
        });
        app.MapPost("/api/simulation/{id}/reset",(string id)=>
        {
            lock(server.Lock)
            {
                var model=models.FirstOrDefault(m=>m.Device.Id==id);
                if(model is null) return Results.NotFound();
                model.Reset();
                File.AppendAllText(Path.Combine(path,"truth.jsonl"),JsonSerializer.Serialize(new {time=DateTimeOffset.UtcNow,device=id,action="reset"})+"\n");
                return Results.Ok();
            }
        });
        async Task Loop()
        {
            var token=app.Lifetime.ApplicationStopping;
            using var timer=new PeriodicTimer(TimeSpan.FromSeconds(LabFleet.Interval));
            try { while(await timer.WaitForNextTickAsync(token)) Update(); }
            catch(OperationCanceledException) when(token.IsCancellationRequested) {}
        }
        async Task Register()
        {
            using var http=new HttpClient { BaseAddress=new Uri(Environment.GetEnvironmentVariable("CONFIGURATION_URL") ?? "http://lab-registry:5300") };
            var connection=new ModbusInterface("lab","ModbusTcp",JsonSerializer.SerializeToElement(new {host="lab-simulator",port=1502}));
            var token=app.Lifetime.ApplicationStopping;
            while(!token.IsCancellationRequested)
            {
                try
                {
                    foreach(var m in models)
                    {
                        using var exists=await http.GetAsync("/devices/"+m.Device.Id,token);
                        if(exists.StatusCode!=HttpStatusCode.NotFound) { exists.EnsureSuccessStatusCode(); continue; }
                        using var current=await http.GetAsync("/interfaces/lab",token);
                        using var created=current.StatusCode==HttpStatusCode.NotFound ?
                            await http.PostAsJsonAsync("/devices/with-interface",new DeviceWithInterface(m.Device,connection),token) :
                            await http.PostAsJsonAsync("/devices",m.Device,token);
                        created.EnsureSuccessStatusCode();
                    }
                    return;
                }
                catch(Exception e) when(e is HttpRequestException) { app.Logger.LogWarning("Registry unavailable. Retrying."); }
                await Task.Delay(2000,token);
            }
        }
        var loop=Loop();
        var registration=Register();
        try { await app.RunAsync(); }
        finally {
            try { await Task.WhenAll(loop,registration); }
            catch(OperationCanceledException) when(app.Lifetime.ApplicationStopping.IsCancellationRequested) {}
        }
    }
}
