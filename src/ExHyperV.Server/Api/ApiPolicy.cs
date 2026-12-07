using System.Reflection;
using ExHyperV.Server.Hosting;
using ExHyperV.Server.Localization;

namespace ExHyperV.Server.Api;

internal sealed class ApiPolicy(ApiCatalog catalog, LaunchOptions launch)
{
    public bool Visible(MemberInfo member) => catalog.IsClassified(member) && launch.Toolsets.Contains(catalog.Group(member));

    public void Demand(MemberInfo member, bool write = false)
    {
        if (!Visible(member)) throw new UnauthorizedAccessException(L.Format("Policy_ToolsetDisabled", catalog.Group(member)));
        if (launch.ReadOnly && (write || !catalog.ContractReviewed || !catalog.IsReadOnly(member)))
            throw new UnauthorizedAccessException(L.Get("Policy_ReadOnlyBlocked"));
    }

    // Decoding a model can invoke constructors. Apply the same policy before that invocation.
    public void DemandConstruction(ConstructorInfo constructor)
    {
        if (!Visible(constructor)) throw new UnauthorizedAccessException(L.Get("Codec_ModelToolsetDisabled"));
        if (launch.ReadOnly && ApiValuePolicy.HasIdentity(constructor.DeclaringType!))
            throw new UnauthorizedAccessException(L.Get("Policy_ReadOnlyModelOnly"));
    }
}
