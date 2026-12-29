using System;

namespace ZeroEngine.AI.Life
{
    public sealed partial class PopulationDirector
    {
        private bool EligibleWorker(in LifeRecord p) =>
            p.Alive && p.May(LifePermissions.Work) && p.Stage(_rules) == LifeStage.WorkingAge;
        private bool CanWork(in LifeRecord p) => EligibleWorker(p) && !p.Travelling && p.Health == Wellbeing.Well;

        private void ResetBudgets()
        {
            for (int i = 0; i < _supply.Length; i++)
            {
                var supply = _supply[i];
                _portions[i] = supply.Meals;
                _drinks[i] = supply.Water;
                _shelter[i] = supply.Beds;
                _treatment[i] = supply.CareSlots;
                _working[i] = supply.Jobs;
            }
        }

        // All inhabitants receive a first share before anyone can take the last share.
        // Rotate the first claim without using collection iteration order or a shared RNG.
        private void Distribute()
        {
            ResetBudgets();
            for (int i = 0; i < _census.Length; i++)
            {
                ref var c = ref _census[i];
                c.ServedMeals = c.ServedWater = c.Treated = c.Unhoused = c.Hungry = c.SeatsPlanned = 0;
            }
            if (_count == 0) return;
            for (int k = 0; k < _count; ++k)
            {
                int i = (int)((Day + k) % _count);
                ref var p = ref _people[i];
                if (!p.Alive) continue;
                int d = _districts[p.District];
                if (_supply[d].ReceiptsRequired) continue;
                ref var s = ref _service[i];
                s = new LivingReceipt { Person = p.Id };
                if (p.Sheltered && _shelter[d] > 0) { s.HasShelter = true; --_shelter[d]; }
                if (_treatment[d] > 0 && p.Health == Wellbeing.Ill)
                {
                    s.ReceivedCare = true;
                    --_treatment[d];
                }
                if (_working[d] > 0 && p.HasJob && CanWork(p)) { s.Worked = true; --_working[d]; }
            }
            int passes = Math.Max(_rules.MealsPerDay, _rules.WaterPerDay);
            for (int round = 0; round < passes; ++round)
            {
                int offset = (int)((Day + round * 67L) % _count);
                for (int k = 0; k < _count; ++k)
                {
                    int i = (offset + k) % _count;
                    ref var p = ref _people[i];
                    if (!p.Alive) continue;
                    int d = _districts[p.District];
                    if (_supply[d].ReceiptsRequired) continue;
                    ref var s = ref _service[i];
                    if (round == 0 && !s.HasShelter && _shelter[d] > 0) { s.HasShelter = true; --_shelter[d]; }
                    if (round == 0 && !s.Worked && _working[d] > _pendingWorkers[d] && CanWork(p))
                    {
                        s.Worked = true;
                        --_working[d];
                    }
                    if (round < _rules.MealsPerDay && _portions[d] > 0) { ++s.Meals; --_portions[d]; }
                    if (round < _rules.WaterPerDay && _drinks[d] > 0) { ++s.Water; --_drinks[d]; }
                }
            }
        }

        private void UpdateLives()
        {
            for (int i = 0; i < _count; ++i)
            {
                ref var p = ref _people[i];
                if (!p.Alive) continue;
                ref var s = ref _service[i];
                int slot = _districts[p.District];
                ref var c = ref _census[slot];
                c.ServedMeals += s.Meals;
                c.ServedWater += s.Water;
                p.Sheltered = s.HasShelter;
                c.MealsDelivered += s.Meals;
                c.WaterDelivered += s.Water;
                if (s.Worked) ++c.ConfirmedShifts;
                if (!s.HasShelter) { ++c.Unhoused; ++c.UnhousedDays; }
                if (s.Meals < _rules.MealsPerDay) { ++c.Hungry; ++c.UnderfedDays; }
                if (s.ReceivedCare) ++c.Treated;
                bool seeking = CanWork(p) && !s.Worked;
                p.Unemployment += ((seeking ? 1 : 0) - p.Unemployment) * .045;
                double foodGap = 1 - (double)s.Meals / _rules.MealsPerDay;
                double waterGap = 1 - (double)s.Water / _rules.WaterPerDay;
                double lack = .32 * foodGap + .32 * waterGap + (s.HasShelter ? 0 : .19) +
                    .10 * p.Unemployment + .07 * (1 - _supply[slot].Safety * .01);
                p.Strain += (lack - p.Strain) * .064;
                if (s.Worked)
                {
                    if (!p.HasJob) Add(PopulationEventType.Worker, p);
                    ++p.EmployedDays;
                    if (!HasIdentities && p.EmployedDays % 90 == 0 && p.Skill < 100) p.Skill++;
                }
                p.HasJob = s.Worked;
                if (p.May(LifePermissions.Age) && !p.StoryProtected)
                {
                    var previous = p.Stage(_rules);
                    ++p.AgeDays;
                    LifeStage stage = p.Stage(_rules);
                    if (stage != previous)
                    {
                        Add(PopulationEventType.BirthdayStage, p);
                        if (stage == LifeStage.WorkingAge)
                        {
                            p.Guardian = 0;
                            p.LastChange = Day;
                        }
                        if (stage == LifeStage.Elder)
                        {
                            ++c.Retired;
                            Add(PopulationEventType.Retired, p);
                            p.HasJob = false;
                        }
                    }
                }

                if (p.May(LifePermissions.Mortality) && !p.StoryProtected)
                {
                    double mortality = LifeMath.NaturalHazard(_rules, p, s.ReceivedCare);
                    if (Draw(p.Id, 1) < LifeMath.Chance(mortality, 1, _rules.Year))
                    {
                        if (CanRelease(i, out long substitute))
                        {
                            ReleasePerson(i, substitute);
                            continue;
                        }
                        ++DeferredDeaths;
                    }
                }
                if (p.Health == Wellbeing.Ill)
                {
                    double quality = s.ReceivedCare ? 1.45 : .52;
                    double recovery = quality * (1 - .55 * p.Strain) * _rules.Year / _rules.RecoveryDays;
                    if (Day > p.IllSince && Draw(p.Id, 2) < LifeMath.Chance(recovery, 1, _rules.Year))
                    {
                        p.Health = Wellbeing.Convalescing;
                        p.WellAt = Day + _rules.ConvalescenceDays;
                        ++c.Recoveries;
                        Add(PopulationEventType.Recovery, p);
                    }
                }
                else if (p.Health == Wellbeing.Convalescing)
                {
                    if (Day >= p.WellAt)
                    {
                        p.Health = Wellbeing.Well;
                        p.IllSince = p.WellAt = 0;
                        Add(PopulationEventType.ReturnToHealth, p);
                    }
                }
                else if (p.May(LifePermissions.Illness))
                {
                    double rate = _rules.IllnessPerYear * (1 + 2.4 * p.Strain) *
                        (p.Stage(_rules) == LifeStage.Elder ? 1.4 : 1);
                    if (Draw(p.Id, 3) < LifeMath.Chance(rate, 1, _rules.Year))
                    {
                        p.Health = Wellbeing.Ill;
                        p.IllSince = Day;
                        p.HasJob = false;
                        ++c.NewIllnesses;
                        Add(PopulationEventType.Illness, p);
                    }
                }
            }
        }

        private bool CanRelease(int index, out long substitute)
        {
            substitute = 0;
            ref var p = ref _people[index];
            if (p.Unsettled || p.Travelling || p.ChildDue > 0 ||
                p.Partner > 0 && Find(p.Partner).ChildDue > 0) return false;
            bool dependent = false;
            for (int i = _families[p.Household]; i >= 0; i = _nextKin[i])
            {
                if (i == index || !_people[i].Alive) continue;
                var candidate = _people[i];
                if (candidate.Guardian == p.Id) dependent = true;
                if (candidate.AgeDays / _rules.Year < _rules.Adult || candidate.StoryProtected ||
                    candidate.Unsettled || candidate.Travelling || !candidate.May(LifePermissions.FamilyGrowth)) continue;
                if (substitute == 0 || candidate.Id == p.Partner) substitute = candidate.Id;
            }
            return !dependent || substitute != 0;
        }

        private void ReleasePerson(int index, long successor)
        {
            ref var p = ref _people[index];
            for (int i = _families[p.Household]; i >= 0; i = _nextKin[i])
            {
                ref var dependent = ref _people[i];
                if (!dependent.Alive || dependent.Guardian != p.Id) continue;
                dependent.Guardian = successor;
                Add(PopulationEventType.CaregiverChanged, dependent, successor);
            }
            if (p.Partner != 0)
            {
                int other = _index[p.Partner];
                _people[other].Partner = 0;
                _people[other].LastChange = Day;
                p.Partner = 0;
            }
            p.Health = Wellbeing.Deceased;
            p.DiedOn = Day;
            p.Guardian = p.IllSince = p.WellAt = 0;
            p.HasJob = false;
            Living--;
            _census[_districts[p.District]].Deaths++;
            Add(PopulationEventType.Death, p);
        }

        private void DeliverChildren()
        {
            int limit = _count;
            for (int i = 0; i < limit; i++)
            {
                var parent = _people[i];
                if (parent.ChildDue == 0 || parent.ChildDue > Day) continue;
                var partner = Find(parent.Partner);
                if (!parent.Alive || !partner.Alive || partner.District != parent.District ||
                    parent.Travelling || partner.Travelling || _count >= _rules.RosterLimit)
                    throw new InvalidOperationException("Invalid reserved family slot.");
                if (_count == _people.Length)
                {
                    int size = Math.Min(_rules.RosterLimit, _people.Length * 2);
                    Array.Resize(ref _people, size);
                    Array.Resize(ref _nextKin, size);
                    Array.Resize(ref _service, size);
                }
                _people[i].ChildDue = 0;
                _people[i].LastGrowth = Day;
                _people[_index[parent.Partner]].LastGrowth = Day;
                var child = new LifeRecord
                {
                    Id = _next++, Household = parent.Household, District = parent.District,
                    OriginDistrict = parent.District, BornOn = Day,
                    ParentA = parent.Id, ParentB = parent.Partner, Guardian = parent.Id,
                    Permissions = LifePermissions.Ordinary, LastChange = Day,
                    Empathy = (int)(Draw(parent.Id, 4) * 101), Sociability = (int)(Draw(parent.Id, 5) * 101),
                    Resolve = (int)(Draw(parent.Id, 6) * 101)
                };
                _index.Add(child.Id, _count);
                _people[_count++] = child;
                Living++;
                _census[_districts[child.District]].Births++;
                Add(PopulationEventType.Born, child, parent.Id);
            }
            if (_count != limit) RebuildFamilies();
        }

        private void PlanGrowth()
        {
            int scheduled = 0;
            foreach (var counts in _census) scheduled += counts.ReservedBirths;
            for (int i = 0; i < _count; ++i)
            {
                ref var a = ref _people[i];
                if (!a.Alive || a.Partner == 0 || a.Id > a.Partner || !MayGrow(a)) continue;
                ref var b = ref _people[_index[a.Partner]];
                if (!MayGrow(b) || a.Household != b.Household) continue;
                int d = _districts[a.District];
                ref var c = ref _census[d];
                int room = c.Capacity - c.Residents - c.ReservedBirths - c.ReservedArrivals;
                if (room < 1 || c.FreeBeds < 1) continue;
                int used = 0;
                for (int j = _families[a.Household]; j >= 0; j = _nextKin[j]) used += _people[j].ChildDue > 0 ? 2 : 1;
                if (used >= _rules.FamilyLimit || (!a.HasJob && !b.HasJob)) continue;
                double tie = Relation(a.Id, b.Id).Affinity + Relation(b.Id, a.Id).Affinity;
                double support = Math.Max(.05, 1 - .5 * (a.Strain + b.Strain)) * Math.Max(.15, 1 + .15 * tie);
                if (!a.Sheltered || !b.Sheltered) continue;
                if (Draw(a.Id, 7) >= LifeMath.Chance(_rules.GrowthPerYear * support, _rules.LinkReviewDays, _rules.Year)) continue;
                if (_count + scheduled >= _rules.RosterLimit)
                {
                    UnmetGrowth++;
                    Add(PopulationEventType.LostOpportunity, a);
                    continue;
                }
                a.ChildDue = Day + _rules.GrowthWait;
                c.ReservedBirths++;
                scheduled++;
                c.FreeBeds--;
                Add(PopulationEventType.ExpectedChild, a, b.Id);
            }
        }

        private bool MayGrow(in LifeRecord a)
        {
            long years = a.AgeDays / _rules.Year;
            return !a.StoryProtected && !a.Unsettled && !a.Travelling && a.May(LifePermissions.FamilyGrowth) &&
                a.ChildDue == 0 && a.Health == Wellbeing.Well && years >= _rules.Adult && years < _rules.LastParentAge &&
                (a.LastGrowth == 0 || Day - a.LastGrowth >= _rules.GrowthCooldown) &&
                Day - a.LastChange >= _rules.MinimumResidence;
        }
    }
}
