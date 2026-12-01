using AgriSage.Application.Features.Content;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Exchanges;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Invoices;
using AgriSage.Application.Features.Returns;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Advisory;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Diagnosis.Entities;
using AgriSage.Domain.Features.Exchanges.Entities;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Invoices.Entities;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using static AgriSage.UnitTests.Domain.Features.Orders.OrderTestData;
using static AgriSage.UnitTests.Domain.Features.Products.CatalogTestData;

namespace AgriSage.UnitTests;

// One separately reported test per UTCID in Report5, FO39-FO60. No database or external service is used.
public sealed class Report5NewFeatureMatrixTests
{
    public static IEnumerable<object[]> Cases()
    {
        (string Name, int Count)[] functions = [
            ("InvoiceListValidation",14),("InvoiceEmailValidation",8),("InvoiceEmailComplete",4),("InvoiceEmailFail",5),
            ("CreateExchangeValidation",10),("ExchangeSettlement",8),("CompleteExchangeValidation",10),
            ("CropSeasonValidation",12),("SeasonDueDate",8),("SeasonCalendarResolve",7),("SeasonSequence",6),
            ("DebtPolicyValidation",8),("DebtFollowUpValidation",12),("DebtPromiseStatus",8),
            ("AiProviderConfiguration",10),("ArticleValidation",10),("ContactRequestValidation",9),
            ("SeasonalSuggestionTarget",6),("SeasonalDemandFactor",8),("PermissionInheritance",5),
            ("ProblemSearchRank",7),("SeasonalSuggestionRun",8)];
        foreach (var (name,count) in functions)
            for (var id=1;id<=count;id++) yield return [name,id];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Report", "Report5")]
    public void Matrix_case(string function, int utcId)
    {
        switch (function)
        {
            case "InvoiceListValidation": InvoiceList(utcId); break;
            case "InvoiceEmailValidation": EmailValidation(utcId); break;
            case "InvoiceEmailComplete": EmailComplete(utcId); break;
            case "InvoiceEmailFail": EmailFail(utcId); break;
            case "CreateExchangeValidation": CreateExchange(utcId); break;
            case "ExchangeSettlement": Settlement(utcId); break;
            case "CompleteExchangeValidation": CompleteExchange(utcId); break;
            case "CropSeasonValidation": CropSeasonValidation(utcId); break;
            case "SeasonDueDate": DueDate(utcId); break;
            case "SeasonCalendarResolve": ResolveSeason(utcId); break;
            case "SeasonSequence": Sequence(utcId); break;
            case "DebtPolicyValidation": DebtPolicy(utcId); break;
            case "DebtFollowUpValidation": FollowUpValidation(utcId); break;
            case "DebtPromiseStatus": PromiseStatus(utcId); break;
            case "AiProviderConfiguration": Provider(utcId); break;
            case "ArticleValidation": Article(utcId); break;
            case "ContactRequestValidation": Contact(utcId); break;
            case "SeasonalSuggestionTarget": Target(utcId); break;
            case "SeasonalDemandFactor": DemandFactor(utcId); break;
            case "PermissionInheritance": Permission(utcId); break;
            case "ProblemSearchRank": Search(utcId); break;
            case "SeasonalSuggestionRun": SuggestionRun(utcId); break;
            default: throw new ArgumentOutOfRangeException(nameof(function));
        }
    }

    private static void InvoiceList(int id)
    {
        var day = new DateOnly(2026,11,23);
        var request = id switch {
            1 => new InvoiceListRequest(),
            2 => new() { FromDate=day, ToDate=day },
            3 => new() { FromDate=day.AddDays(1), ToDate=day },
            4 => new() { MinAmount=0, MaxAmount=0 },
            5 => new() { MinAmount=-0.01m },
            6 => new() { MaxAmount=0.001m },
            7 => new() { MinAmount=200, MaxAmount=100 },
            8 => new() { MaxAmount=9999999999999999.99m },
            9 => new() { MaxAmount=10000000000000000m },
            10 => new() { EmailStatus=" sent " },
            11 => new() { EmailStatus="PAID" },
            12 => new() { OrderId=Guid.Empty },
            13 => new() { FromDate=DateOnly.MinValue },
            14 => new() { ToDate=DateOnly.MaxValue },
            _ => throw new ArgumentOutOfRangeException(nameof(id)) };
        Assert.Equal(id is 1 or 2 or 4 or 8 or 10, new InvoiceListValidator().Validate(request).IsValid);
    }

    private static void EmailValidation(int id)
    {
        var recipient = id switch {
            1 or 7 => "khach@example.test", 2 => "", 3 => "bad-address", 4 => "A <a@example.test>",
            5 => "a@example.test,b@example.test", 6 => "a@b.test\r\nBcc:c@d.test",
            8 => new string('a',243)+"@example.test", _ => throw new ArgumentOutOfRangeException(nameof(id)) };
        if (id==8) Assert.Equal(256,recipient.Length);
        Assert.Equal(id==1,new InvoiceEmailValidator().Validate(new InvoiceEmailRequest(recipient,id==7?Guid.Empty:Guid.NewGuid())).IsValid);
    }

    private static InvoiceEmail NewEmail() => new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"a@example.test");
    private static readonly DateTimeOffset SentAt = new(2026,11,26,3,0,0,TimeSpan.Zero);
    private static void EmailComplete(int id)
    {
        var email=NewEmail();
        if(id==2)email.Complete(SentAt);
        if(id is 3 or 4)email.Fail(id==4);
        var before=(email.Status,email.SentAt);
        if(id==1){email.Complete(SentAt);Assert.Equal(("SENT",(DateTimeOffset?)SentAt),(email.Status,email.SentAt));}
        else{Assert.Throws<DomainException>(()=>email.Complete(SentAt));Assert.Equal(before,(email.Status,email.SentAt));}
    }
    private static void EmailFail(int id)
    {
        var email=NewEmail();
        if(id==3)email.Complete(SentAt);
        if(id is 4 or 5)email.Fail(id==5);
        var before=(email.Status,email.SentAt);
        if(id<=2){email.Fail(id==2);Assert.Equal(id==2?"UNKNOWN":"FAILED",email.Status);Assert.Null(email.SentAt);}
        else{Assert.Throws<DomainException>(()=>email.Fail());Assert.Equal(before,(email.Status,email.SentAt));}
    }

    private static void CreateExchange(int id)
    {
        var key=Guid.NewGuid();
        var request=new CreateExchangeRequest(key,Guid.NewGuid(),"Reason",[new(key,1,"OTHER",OriginalStockMovementItemId:key)],[new(key,key,1)]);
        request=id switch {
            2=>request with {Reason=" "}, 3=>request with {RequestKey=Guid.Empty},
            4=>request with {Items=[new(key,1,"OTHER")]}, 5=>request with {Replacements=[]},
            6=>request with {Replacements=[new(key,key,1),new(key,key,1)]},
            7=>request with {Replacements=[new(key,key,0)]},8=>request with {Replacements=[null!]},
            9=>request with {Reason=new string('r',1000)},10=>request with {Reason=new string('r',1001)},_=>request};
        Assert.Equal(id is 1 or 9,new CreateExchangeRequestValidator().Validate(request).IsValid);
    }

    private static void Settlement(int id)
    {
        var (order,item)=CreateConfirmedOrderWithItem();order.RecordFulfillment(item.Id,BaseQuantity,StaffId,Now);
        var exchange=new SalesExchange(new SalesReturn(order,"RT-REPORT",StaffId,Now),Guid.NewGuid(),new string('a',64),StaffId,"Wrong product");
        exchange.AddReplacement(item);
        if(id!=6)exchange.Approve();
        if(id is not (6 or 7))exchange.Receive();
        if(id==8)
        {
            exchange.FinishInspection(0);
            var replacement=new Order(order.StoreId,"SO-REPLACEMENT",OrderSource.Counter,CustomerType.Registered,StaffId,
                "Farmer",SettlementType.FullPayment,FulfillmentType.Pickup,order.FarmerProfileId);
            var (product,_,box)=CreateProductWithPackagings();
            var replacementItem=replacement.AddItem(CreateStoreProduct(product),box,product.Sku,product.Name,"Box of 6",BoxQuantity,BoxPrice);
            replacement.Confirm(StaffId,Now);replacement.RecordFulfillment(replacementItem.Id,BaseQuantity,StaffId,Now);
            exchange.Complete(replacement,240000,"Receipt",Now);
        }
        var before=(exchange.Status,exchange.Difference);
        decimal[] credits=[0,200000,240000,300000,-1,0,0,0];
        if(id<=4){exchange.FinishInspection(credits[id-1]);Assert.Equal(ExchangeStatus.ReadyToComplete,exchange.Status);Assert.Equal(240000-credits[id-1],exchange.Difference);}
        else{Assert.Throws<DomainException>(()=>exchange.FinishInspection(credits[id-1]));Assert.Equal(before,(exchange.Status,exchange.Difference));}
    }

    private static void CompleteExchange(int id)
    {
        var key=Guid.NewGuid();var request=new CompleteExchangeRequest(-60000,"Receipt",[new(key,key,1)]);
        request=id switch {
            2=>request with {ConfirmedDifference=0},3=>request with {ConfirmedDifference=40000},4=>request with {ConfirmedDifference=0.001m},
            5=>request with {SettlementReference=" "},6=>request with {SettlementReference=new string('r',201)},7=>request with {Lots=[]},
            8=>request with {Lots=[new(key,key,1),new(key,key,1)]},9=>request with {Lots=[null!]},10=>request with {Lots=[new(key,key,0)]},_=>request};
        Assert.Equal(id<=3,new CompleteExchangeRequestValidator().Validate(request).IsValid);
    }

    private static CropSeason DongXuan() => new(Guid.NewGuid(),"DX-2026","Dong Xuan","RICE",new(2026,10,15),new(2027,2,15),new(2027,3,15),30);
    private static CropSeason HeThu(Guid store,string code="HT-2027",int offset=0) => new(store,code,"He Thu","RICE",new DateOnly(2027,2,15).AddDays(offset),new(2027,7,15),new(2027,8,15),30);
    private static void CropSeasonValidation(int id)
    {
        var request=new CreateCropSeasonRequest("DX-2026","Dong Xuan",new(2027,2,15),new(2027,3,15),30,new(2026,10,15));
        request=id switch {
            2=>request with {GraceDays=0},3=>request with {GraceDays=365},4=>request with {GraceDays=-1},5=>request with {GraceDays=366},
            6=>request with {HarvestEnd=request.HarvestStart},7=>request with {HarvestEnd=request.HarvestStart.AddDays(-1)},
            8=>request with {OrderWindowStart=request.HarvestStart},9=>request with {Code=""},10=>request with {Code=new string('c',31)},
            11=>request with {Name=new string('n',151)},12=>request with {SeasonalRuleId=Guid.Empty},_=>request};
        Assert.Equal(id<=3,new CreateCropSeasonRequestValidator().Validate(request).IsValid);
    }
    private static void DueDate(int id)
    {
        var fulfilled=id switch {3=>new DateOnly(2027,4,14),4=>new(2027,4,15),_=>new(2027,3,15)};
        int? cap=id switch {2=>10,5=>1,8=>0,_=>null};int term=id switch {6=>0,7=>-1,_=>30};
        var season=id is 5 or 6 or 7?null:DongXuan();
        if(id>=7){Assert.Throws<DomainException>(()=>SeasonCalendar.ComputeDue(season,fulfilled,term,cap));return;}
        DateOnly[] expected=[new(2027,4,14),new(2027,3,25),new(2027,4,14),new(2027,5,15),new(2027,4,14),new(2027,3,15)];
        var actual=SeasonCalendar.ComputeDue(season,fulfilled,term,cap);
        Assert.Equal(expected[id-1],actual.DueDate);Assert.Equal(id==2?"CAPPED":id>=4?"TERM_DAYS":"SEASON",actual.Rule);Assert.Equal(id==4,actual.LateForSeason);
    }
    private static void ResolveSeason(int id)
    {
        var dx=DongXuan();var ht=HeThu(dx.StoreId);
        if(id==6)dx.Close(Guid.NewGuid(),SentAt,"{}",new(2027,5,1));
        string[] dates=["2026-10-14","2026-10-15","2026-12-06","2027-02-14","2027-02-15","2026-12-06","2026-12-06"];
        var result=SeasonCalendar.Resolve(id==7?[]:[dx,ht],DateOnly.Parse(dates[id-1]));
        Assert.Equal(id is 2 or 3 or 4?"DX-2026":id==5?"HT-2027":null,result?.Code);
    }
    private static void Sequence(int id)
    {
        var dx=DongXuan();var ht=HeThu(dx.StoreId,id==4?"DX-2026":"HT-2027",id==5?1:id==6?-1:0);
        CropSeason[] seasons=id==1?[]:id==2?[dx]:[dx,ht];
        if(id>=4)Assert.Throws<DomainException>(()=>SeasonCalendar.ValidateSequence(seasons));else SeasonCalendar.ValidateSequence(seasons);
    }
    private static void DebtPolicy(int id)
    {
        var policy=new StoreDebtPolicy(Guid.NewGuid());
        var before=(policy.DefaultGraceDays,policy.OwnerReviewAfterRollovers,policy.OnTimeSeasonsForLimitRaise,policy.MaxCreditTermDays,policy.MaxTotalExtensionDays);
        void Update()=>policy.Update(id==2?0:id==3?366:30,DebtReminderOffsets.Default,1,id==4?0:2,id==5?0:2,id==6?0:null,id==7?0:id==8?1:365);
        if(id is 1 or 2 or 8){Update();Assert.Equal(id==2?0:30,policy.DefaultGraceDays);Assert.Equal(id==8?1:365,policy.MaxTotalExtensionDays);}
        else{Assert.Throws<DomainException>(Update);Assert.Equal(before,(policy.DefaultGraceDays,policy.OwnerReviewAfterRollovers,policy.OnTimeSeasonsForLimitRaise,policy.MaxCreditTermDays,policy.MaxTotalExtensionDays));}
    }
    private static void FollowUpValidation(int id)
    {
        var request=new DebtFollowUpRequest("PHONE_CALL","NO_ANSWER");var date=new DateOnly(2026,12,5);
        request=id switch {
            2=>request with {Channel="UNKNOWN"},3=>request with {Outcome="UNKNOWN"},4=>request with {Channel="OTHER",Note=""},
            5=>request with {Channel="OTHER",Note="Local association"},6=>request with {Outcome="PROMISED"},
            7=>request with {Outcome="PROMISED",PromisedDate=date},8=>request with {Outcome="REFUSED",PromisedDate=date},
            9=>request with {Outcome="PROMISED",PromisedDate=date,PromisedAmount=0},10=>request with {Outcome="PROMISED",PromisedDate=date,PromisedAmount=1.001m},
            11=>request with {Note=new string('n',1000)},12=>request with {Note=new string('n',1001)},_=>request};
        Assert.Equal(id is 1 or 5 or 7 or 11,new DebtFollowUpRequestValidator().Validate(request).IsValid);
    }
    private static void PromiseStatus(int id)
    {
        var date=new DateOnly(2026,12,5);
        decimal[] paid=[0,200000,100000,0,0,0,300000,499999];
        var actual=DebtFollowUpPolicy.PromiseStatus(id==1?null:date,id>=7?null:200000,500000,id==8?0:300000,
            paid[id-1],id==3?200000:paid[id-1],id==4?0:500000,id==6?date.AddDays(1):date);
        DebtPromiseStatus?[] expected=[null,DebtPromiseStatus.Kept,DebtPromiseStatus.Late,DebtPromiseStatus.Cleared,DebtPromiseStatus.Waiting,DebtPromiseStatus.Broken,DebtPromiseStatus.Kept,DebtPromiseStatus.Waiting];
        Assert.Equal(expected[id-1],actual);
    }
    private static void Provider(int id)
    {
        var setting=new AiProviderSetting("ANTHROPIC","test-vision");if(id<=8)setting.SetApiKey("test-ciphertext","test");
        var before=(setting.ModelId,setting.TimeoutSeconds,setting.IsEnabled);
        var model=id==6?" ":id is 7 or 8?new string('m',id==7?100:101):"test-vision";
        var timeout=id switch {2=>10,3=>300,4=>9,5=>301,_=>60};
        void Configure()=>setting.Configure(model,timeout,id!=10);
        if(id is 1 or 2 or 3 or 7 or 10){Configure();Assert.Equal((model,timeout,id!=10),(setting.ModelId,setting.TimeoutSeconds,setting.IsEnabled));}
        else{Assert.Throws<DomainException>(Configure);Assert.Equal(before,(setting.ModelId,setting.TimeoutSeconds,setting.IsEnabled));}
    }
    private static void Article(int id)
    {
        var request=new ArticleRequest("Title","crop-advice","Content",ThumbnailUrl:"https://example.test/leaf.png");
        request=id switch {
            2=>request with {Title=""},3=>request with {Title=new string('t',255)},4=>request with {Title=new string('t',256)},
            5=>request with {Slug="Invalid Slug"},6=>request with {Content=""},7=>request with {Summary=new string('s',1001)},
            8=>request with {ThumbnailUrl=""},9=>request with {ThumbnailUrl="javascript:alert(1)"},10=>request with {ThumbnailUrl="http://example.test/leaf.png"},_=>request};
        Assert.Equal(id is 1 or 3 or 10,new ArticleRequestValidator().Validate(request).IsValid);
    }
    private static void Contact(int id)
    {
        var request=new ContactRequestCreate("QA Farmer","Crop advice","Message","0912345678");
        request=id switch {
            2=>request with {ContactPhone=null,ContactEmail="khach@example.test"},3=>request with {ContactPhone="",ContactEmail=""},
            4=>request with {ContactEmail="invalid-address"},5=>request with {ContactPhone="abc"},6=>request with {Subject=""},
            7=>request with {ContactName=new string('n',151)},8=>request with {Message=new string('m',10000)},9=>request with {Message=new string('m',10001)},_=>request};
        Assert.Equal(id is 1 or 2 or 8,new ContactRequestCreateValidator().Validate(request).IsValid);
    }
    private static void Target(int id)
    {
        long?[] sold=[600,600,600,600,140,null];int[] saleDays=[10,10,10,2,3,0];int[] observed=[60,60,13,60,14,0];
        long?[] expected=[215,300,null,null,215,null];
        Assert.Equal(expected[id-1],SeasonalSuggestionRules.SuggestedTarget(sold[id-1],saleDays[id-1],observed[id-1],id==2?300:id==6?100:null,7,14,5));
    }
    private static void DemandFactor(int id)
    {
        (decimal? Season,decimal? Baseline)[] pairs=id switch {
            1=>[(4.8m,2m)],2=>[(1.5m,1m),(2m,1m),(3m,1m)],3=>[(1.2m,1m),(1.6m,1m),(2.2m,1m),(4m,1m)],
            4=>[(1.25m,1m)],5=>[(40m,1m)],6=>[(0m,3m)],7=>[],8=>[(null,2m),(3m,null),(3m,0m),(6m,2m)],_=>throw new ArgumentOutOfRangeException(nameof(id))};
        decimal[] expected=[2.4m,2m,1.9m,1.3m,5m,0.1m,1.5m,3m];int[] count=[1,3,4,1,1,1,0,1];
        Assert.Equal(new SeasonalSuggestionRules.DemandFactorResult(expected[id-1],id!=7,count[id-1]),SeasonalSuggestionRules.DemandFactor(pairs));
    }
    private static void Permission(int id)
    {
        var row=new StoreMemberPermission(Guid.NewGuid(),Guid.NewGuid(),id==3?false:id==5?null:true);
        var identity=(row.Id,row.StoreMemberId,row.PermissionId);bool? grant=id==1?true:id==2?false:null;
        row.SetGrant(grant);Assert.Equal(grant,row.IsGranted);Assert.Equal(identity,(row.Id,row.StoreMemberId,row.PermissionId));
    }
    private static void Search(int id)
    {
        ProblemSearch.Candidate[] all=[new(Guid.NewGuid(),"Dao on","chay la",null),new(Guid.NewGuid(),"Kho van",null,"be la gan mat nuoc"),new(Guid.NewGuid(),"Thieu dam",null,null)];
        if(id==5)
        {
            ProblemSearch.Candidate name=new(Guid.NewGuid(),"Vang la",null,null),keyword=new(Guid.NewGuid(),"Thieu dam","vang la",null),symptom=new(Guid.NewGuid(),"Thieu kali",null,"vang la");
            Assert.Equal([name.Id,keyword.Id,symptom.Id],ProblemSearch.Rank([symptom,keyword,name],"vang la").Select(h=>h.Candidate.Id));return;
        }
        string[] queries=["dao on","đạo ôn","chay la","be la gan mat nuoc","vang la","dao on rep"," "];
        var result=ProblemSearch.Rank(all,queries[id-1]);
        if(id==6){Assert.Empty(result);return;}
        if(id==7){Assert.Equal(["Dao on","Kho van","Thieu dam"],result.Select(h=>h.Candidate.Name));Assert.All(result,h=>Assert.Equal(ProblemSearch.Match.None,h.MatchedBy));return;}
        var hit=Assert.Single(result);Assert.Equal(id==4?"Kho van":"Dao on",hit.Candidate.Name);
        Assert.Equal(id==4?ProblemSearch.Match.Symptom:id==3?ProblemSearch.Match.Keyword:ProblemSearch.Match.Name,hit.MatchedBy);
    }
    private static void SuggestionRun(int id)
    {
        var season=new SeasonalSuggestionSeason("RICE",null,new(2026,12,10),new(2027,2,20),14,new(2025,12,10),new(2026,2,20));
        SeasonalSuggestionLine Line()=>new(Guid.NewGuid(),null,SeasonalProductGroup.Fertilizer,SeasonalSuggestionConfidence.High,"Reason","[]",null,null,null,null);
        var line=Line();IReadOnlyList<SeasonalSuggestionLine> lines=id switch {2=>[],4=>[line,line],5=>[line with {SoldLastSeasonBase=5}],_=>[line,Line()]};
        if(id==6)season=season with {PrepareDays=91};
        if(id is 7 or 8)season=season with {StartsOn=new(2027,1,1),EndsOn=new(2027,7,id==7?2:3)};
        SeasonalSuggestionRun Create()=>SeasonalSuggestionRun.Create(Guid.NewGuid(),id==3?" ":"RULE:REPORT",season,null,null,7,"{}",lines);
        if(id is 1 or 2 or 7){var run=Create();Assert.Equal(id==2?0:2,run.Items.Count);Assert.Equal(Enumerable.Range(1,run.Items.Count),run.Items.Select(i=>i.Rank));}
        else Assert.Throws<DomainException>(()=>Create());
    }
}
