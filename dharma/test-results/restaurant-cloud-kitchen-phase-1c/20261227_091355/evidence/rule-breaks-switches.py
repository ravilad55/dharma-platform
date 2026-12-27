import os,sys
R=os.path.join(os.path.dirname(os.path.abspath(__file__)),'mut','src')
def sub(f,*pairs):
    p=os.path.join(R,f); s=open(p,encoding='utf-8',newline='').read()
    for a,b in pairs:
        assert s.count(a)==1,(f,s.count(a),a); s=s.replace(a,b)
    open(p,'w',encoding='utf-8',newline='').write(s)
open(os.path.join(R,'Restaurant/Domain/Mut.cs'),'w').write('namespace Dharma.Restaurant.Domain;\npublic static class Mut { private static readonly string? N = System.Environment.GetEnvironmentVariable("MUT"); public static bool Is(int n) => N == n.ToString(System.Globalization.CultureInfo.InvariantCulture); }\n')
sub('Restaurant/Application/FoodOutletService.cs',
 ('if (!FoodRolePermissions.MayCreateOutlets','if (!Mut.Is(1) && !FoodRolePermissions.MayCreateOutlets'),
 ('FoodCapability.ViewOutlet) == FoodAccessResult.Granted ?','FoodCapability.ViewOutlet) == FoodAccessResult.Granted || Mut.Is(2) ?'),
 ('case FoodAccessResult.PermissionDenied:','case FoodAccessResult.PermissionDenied when !Mut.Is(3):'),
 ('case FoodAccessResult.OutletNotReachable:','case FoodAccessResult.OutletNotReachable when !Mut.Is(4):'),
 ('if (expected != current.Version)','if (!Mut.Is(5) && expected != current.Version)'),
 ('FoodETag.RequireCurrent(expected, current.Version);','if (!Mut.Is(13)) FoodETag.RequireCurrent(expected, current.Version);'),
 ('if (business.Status == BusinessStatus.Rejected)','if (!Mut.Is(14) && business.Status == BusinessStatus.Rejected)'),
 ('if (outlet.Operation.Archived is not null || (await','if (!Mut.Is(15) && outlet.Operation.Archived is not null || (await'))
sub('Restaurant/Application/FoodPartnerService.cs',
 ('is { Business.Archived: null } details','is { } details && (Mut.Is(6) || details.Business.Archived is null)'),
 ('member.Role == PartnerRole.Owner ? null :','member.Role == PartnerRole.Owner || Mut.Is(7) ? null :'),
 ('return member.Role == PartnerRole.Owner ?','return Mut.Is(8) || member.Role == PartnerRole.Owner ?'),
 ('        if (member is null || previous','        if (member is null && Mut.Is(9)) return previous;\n        if (member is null || previous'))
sub('Dharma.Admin.Api/Authorization/AdminAuthorization.cs',
 ('FoodPartner, Build(new CurrentAccessRequirement(null, RequireActiveAccount: true)','FoodPartner, Build(new CurrentAccessRequirement(null, RequireActiveAccount: !Dharma.Restaurant.Domain.Mut.Is(10))'),
 ('AdminOnly, Build(new CurrentAccessRequirement(new HashSet<string> { RoleCodes.Admin }','AdminOnly, Build(new CurrentAccessRequirement(Dharma.Restaurant.Domain.Mut.Is(11) ? null : new HashSet<string> { RoleCodes.Admin }'))
sub('Dharma.Admin.Api/Controllers/FoodResponses.cs',
 ('own.Role == FoodMemberRole.Owner ?','own.Role == FoodMemberRole.Owner || Mut.Is(12) ?'))
