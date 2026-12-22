// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Collections.Immutable;
using Chrysalis.Plutus.Types;

namespace Chrysalis.Plutus.Cek;

/// <summary>
/// Converts CEK runtime values back to UPLC terms (spec section 2.4.1, Figure 2.11).
/// </summary>
internal static class Discharge
{
    // Node is a CekValue, or a term to substitute under Env. LamCnt counts the lambdas entered: a var with index <= LamCnt is bound inside the term,
    // any other is looked up in Env. Start is -1 until the children are queued, then the index in done where their results begin.
    private readonly record struct Step(object Node, int LamCnt, Environment? Env, int Start);

    // Iterative and depth first: no result depth can overflow the stack (the node has no depth limit).
    internal static Term<DeBruijn> DischargeValue(CekValue value)
    {
        PooledStack<Step> todo = new(16);
        PooledStack<Term<DeBruijn>> done = new(16);
        try
        {
            todo.Push(new(value, 0, null, -1));
            while (todo.Count > 0)
            {
                Step step = todo.Pop();
                if (step.Start < 0)
                {
                    Step pending = step with { Start = done.Count };
                    switch (step.Node)
                    {
                        case VConstant vc:
                            done.Push(new ConstTerm<DeBruijn>(vc.Value));
                            break;
                        case VLambda vl:
                            todo.Push(pending);
                            todo.Push(new(vl.Body, 1, vl.Env, -1));
                            break;
                        case VDelay vd:
                            todo.Push(pending);
                            todo.Push(new(vd.Body, 0, vd.Env, -1));
                            break;
                        case VBuiltin vb:
                            todo.Push(pending);
                            for (int i = vb.ArgCount - 1; i >= 0; i--)
                            {
                                todo.Push(new(vb.Args[i], 0, null, -1));
                            }

                            break;
                        case VConstr vcr:
                            todo.Push(pending);
                            for (int i = vcr.FieldCount - 1; i >= 0; i--)
                            {
                                todo.Push(new(vcr.Fields[i], 0, null, -1));
                            }

                            break;
                        case VarTerm<DeBruijn> v:
                            if (v.Name.Index > step.LamCnt && Environment.Lookup(step.Env, v.Name.Index - step.LamCnt) is { } bound)
                            {
                                todo.Push(new(bound, 0, null, -1));
                            }
                            else
                            {
                                done.Push(v);
                            }

                            break;
                        case LambdaTerm<DeBruijn> l:
                            todo.Push(pending);
                            todo.Push(new(l.Body, step.LamCnt + 1, step.Env, -1));
                            break;
                        case ApplyTerm<DeBruijn> a:
                            todo.Push(pending);
                            todo.Push(new(a.Argument, step.LamCnt, step.Env, -1));
                            todo.Push(new(a.Function, step.LamCnt, step.Env, -1));
                            break;
                        case DelayTerm<DeBruijn> d:
                            todo.Push(pending);
                            todo.Push(new(d.Body, step.LamCnt, step.Env, -1));
                            break;
                        case ForceTerm<DeBruijn> f:
                            todo.Push(pending);
                            todo.Push(new(f.Body, step.LamCnt, step.Env, -1));
                            break;
                        case ConstrTerm<DeBruijn> c:
                            todo.Push(pending);
                            for (int i = c.Fields.Length - 1; i >= 0; i--)
                            {
                                todo.Push(new(c.Fields[i], step.LamCnt, step.Env, -1));
                            }

                            break;
                        case CaseTerm<DeBruijn> cs:
                            todo.Push(pending);
                            for (int i = cs.Branches.Length - 1; i >= 0; i--)
                            {
                                todo.Push(new(cs.Branches[i], step.LamCnt, step.Env, -1));
                            }

                            todo.Push(new(cs.Scrutinee, step.LamCnt, step.Env, -1));
                            break;
                        case Term<DeBruijn> leaf:
                            done.Push(leaf);
                            break;
                        default:
                            throw new InvalidOperationException($"Unknown CekValue type: {step.Node.GetType().Name}");
                    }
                }
                else
                {
                    ReadOnlySpan<Term<DeBruijn>> kids = done.From(step.Start);
                    Term<DeBruijn> node;
                    switch (step.Node)
                    {
                        case VLambda vl:
                            node = new LambdaTerm<DeBruijn>(vl.Parameter, kids[0]);
                            break;
                        case VBuiltin vb:
                            node = new BuiltinTerm<DeBruijn>(vb.Function);
                            for (int i = 0; i < vb.Forces; i++)
                            {
                                node = new ForceTerm<DeBruijn>(node);
                            }

                            for (int i = 0; i < vb.ArgCount; i++)
                            {
                                node = new ApplyTerm<DeBruijn>(node, kids[i]);
                            }

                            break;
                        case VConstr vcr:
                            node = new ConstrTerm<DeBruijn>(vcr.Index, ImmutableArray.Create(kids));
                            break;
                        case LambdaTerm<DeBruijn> l:
                            node = new LambdaTerm<DeBruijn>(l.Parameter, kids[0]);
                            break;
                        case ApplyTerm<DeBruijn>:
                            node = new ApplyTerm<DeBruijn>(kids[0], kids[1]);
                            break;
                        case VDelay or DelayTerm<DeBruijn>:
                            node = new DelayTerm<DeBruijn>(kids[0]);
                            break;
                        case ForceTerm<DeBruijn>:
                            node = new ForceTerm<DeBruijn>(kids[0]);
                            break;
                        case ConstrTerm<DeBruijn> c:
                            node = new ConstrTerm<DeBruijn>(c.Tag, ImmutableArray.Create(kids));
                            break;
                        default:
                            node = new CaseTerm<DeBruijn>(kids[0], ImmutableArray.Create(kids[1..]));
                            break;
                    }

                    done.Truncate(step.Start);
                    done.Push(node);
                }
            }

            return done.Pop();
        }
        finally
        {
            done.Dispose();
            todo.Dispose();
        }
    }
}
