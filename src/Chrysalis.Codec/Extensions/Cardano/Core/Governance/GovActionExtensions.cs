using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Governance;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="GovAction"/> to access governance action properties.
/// </summary>
public static class GovActionExtensions
{
    extension(GovAction self)
    {
        /// <summary>
        /// Gets the governance action type tag.
        /// </summary>
        public int Type => self switch
        {
            ParameterChangeAction parameterChangeAction => parameterChangeAction.Tag,
            HardForkInitiationAction hardForkInitiationAction => hardForkInitiationAction.Tag,
            TreasuryWithdrawalsAction treasuryWithdrawalsAction => treasuryWithdrawalsAction.Tag,
            NoConfidence noConfidence => noConfidence.Tag,
            UpdateCommittee updateCommittee => updateCommittee.Tag,
            NewConstitution newConstitution => newConstitution.Tag,
            InfoAction infoAction => infoAction.Tag,
            null => UnionRefusal.Default<int>(nameof(GovAction))
        };

        /// <summary>
        /// Gets the governance action ID referenced by this action, if applicable.
        /// </summary>
        public GovActionId? ActionId => self switch
        {
            ParameterChangeAction parameterChangeAction => parameterChangeAction.ActionId,
            HardForkInitiationAction hardForkInitiationAction => hardForkInitiationAction.ActionId,
            NoConfidence noConfidence => noConfidence.ActionId,
            UpdateCommittee updateCommittee => updateCommittee.ActionId,
            NewConstitution newConstitution => newConstitution.ActionId,
            _ => null
        };

        /// <summary>
        /// Gets the policy hash from the governance action, if applicable.
        /// </summary>
        public ScriptHash? PolicyHash => self switch
        {
            ParameterChangeAction parameterChangeAction => parameterChangeAction.PolicyHash,
            TreasuryWithdrawalsAction treasuryWithdrawalsAction => treasuryWithdrawalsAction.PolicyHash,
            _ => null
        };
    }
}
