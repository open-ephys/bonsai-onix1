using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    // UHD Switchable (NP1110): 6144 electrodes multiplexed 16 to 1 onto 384 channels by the lookup table
    // in Resources/NP1110ChannelOrder.bin, which was extracted from neuropixels-pxi's Geometry::UHDActive.
    public class NeuropixelsV1UhdSwitchableTests
    {
        static NeuropixelsV1Variant Variant => NeuropixelsV1VariantRegistry.Resolve("NP1110");

        static NeuropixelsNP1110ProbeGroup Np1110ProbeGroup() => TestFixtures.UhdSwitchableNp1();

        [Fact]
        public void HasExpectedElectrodeCountBankCountAndNoInternalReferenceElectrode()
        {
            var variant = Variant;
            Assert.Equal(6144, variant.ElectrodeCount);
            Assert.Equal(16, variant.BankCount);
            Assert.False(variant.HasInternalReferenceElectrode);
        }

        // Computed by hand from the channel_order and column_order arrays in neuropixels-pxi's Geometry.cpp
        // (channel_order[0..15] = 0,2,32,34,63,61,31,29,4,6,36,38,59,57,27,25; column_order = 0,7,1,6,2,5,3,4),
        // not from the embedded table.
        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 29)]
        [InlineData(2, 2)]
        [InlineData(3, 31)]
        [InlineData(4, 32)]
        [InlineData(5, 61)]
        [InlineData(6, 34)]
        [InlineData(7, 63)]
        [InlineData(8, 4)]
        [InlineData(15, 59)]
        public void GetChannel_MatchesHandComputedSpotChecks(int contactIndex, int expectedChannel)
        {
            Assert.Equal(expectedChannel, Variant.GetChannel(contactIndex));
        }

        [Fact]
        public void GetChannel_EveryValueIsInChannelRange()
        {
            var variant = Variant;
            for (int i = 0; i < variant.ElectrodeCount; i++)
                Assert.InRange(variant.GetChannel(i), 0, NeuropixelsV1.ChannelCount - 1);
        }

        [Fact]
        public void GetChannel_EveryChannelIsHitExactlySixteenTimes()
        {
            var variant = Variant;
            var counts = new int[NeuropixelsV1.ChannelCount];
            for (int i = 0; i < variant.ElectrodeCount; i++)
                counts[variant.GetChannel(i)]++;

            Assert.All(counts, count => Assert.Equal(16, count));
        }

        // SelectBank selects 384 contiguous contacts, as for the standard probe, which only works if each
        // such block covers every channel once.
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(7)]
        [InlineData(8)]
        [InlineData(15)]
        public void GetChannel_EachContiguous384ContactBlockCoversEveryChannelExactlyOnce(int bankIndex)
        {
            var variant = Variant;
            int start = bankIndex * NeuropixelsV1.ChannelCount;
            var channels = Enumerable.Range(start, NeuropixelsV1.ChannelCount)
                .Select(variant.GetChannel)
                .ToList();

            Assert.Equal(NeuropixelsV1.ChannelCount, channels.Distinct().Count());
        }

        [Fact]
        public void VariantRegistry_Np1110IsDistinctFromUhdFixed()
        {
            Assert.NotSame(Variant, NeuropixelsV1VariantRegistry.Resolve("NP1100"));
        }

        // Taken from IMEC's UHD_channel-electrode-bank_numbering-mapping.xlsx, a source independent of
        // neuropixels-pxi.
        [Theory]
        [InlineData(0, 0)]      // channel 0, bank 0
        [InlineData(388, 0)]    // channel 0, bank 1
        [InlineData(5766, 0)]   // channel 0, bank 15
        [InlineData(327, 383)]  // channel 383, bank 0
        [InlineData(6081, 383)] // channel 383, bank 15
        public void GetChannel_MatchesOfficialChannelElectrodeBankSpreadsheet(int electrode, int expectedChannel)
        {
            Assert.Equal(expectedChannel, Variant.GetChannel(electrode));
        }

        // The shank configuration shift register has one bit per acquisition channel (384), not one
        // bit per physical electrode (6144): the register is 49 bytes (392 bits) long.
        [Fact]
        public void ShankRegisterElectrodeCount_Is384_NotElectrodeCount()
        {
            Assert.Equal(NeuropixelsV1.ChannelCount, Variant.ShankRegisterElectrodeCount);
        }

        // The register records whether a channel is enabled, not which of its 16 electrodes feeds it, so a
        // contact's register position is its channel.
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(388)]
        [InlineData(6143)]
        public void ShankRegisterPosition_EqualsGetChannel(int contactIndex)
        {
            Assert.Equal(Variant.GetChannel(contactIndex), Variant.ShankRegisterPosition(contactIndex));
        }

        // The register is indexed by channel, with H = 384 / 2 = 192: odd channels have bit index
        // H + 2 - channel / 2 and even channels H + 5 + channel / 2.
        [Fact]
        public void ShankRegisterLayout_MatchesUhdFormula()
        {
            var layout = NeuropixelsV1.MakeShankRegisterLayout(Variant.ShankRegisterElectrodeCount);

            Assert.Equal(392, layout.RegisterBits);
            Assert.Equal(3, layout.GetElectrodeBitIndex(383));
            Assert.Equal(197, layout.GetElectrodeBitIndex(0));
        }

        // Contacts are selected by channel group, not one at a time: 24 groups, each a fixed set of 16
        // channels whichever bank feeds it.
        [Theory]
        [InlineData(0, new[] { 0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30 })]
        [InlineData(1, new[] { 1, 3, 5, 7, 9, 11, 13, 15, 17, 19, 21, 23, 25, 27, 29, 31 })]
        [InlineData(2, new[] { 32, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58, 60, 62 })]
        [InlineData(23, new[] { 353, 355, 357, 359, 361, 363, 365, 367, 369, 371, 373, 375, 377, 379, 381, 383 })]
        public void Np1110ChannelGroupChannels_MatchesConfirmedGrouping(int channelGroup, int[] expectedChannels)
        {
            var channels = NeuropixelsV1VariantRegistry.Np1110ChannelGroupChannels(channelGroup).ToList();

            Assert.Equal(expectedChannels, channels);
        }

        [Fact]
        public void Np1110ChannelGroupChannels_PartitionAllThreeEightyFourChannelsWithNoOverlap()
        {
            var allChannels = Enumerable.Range(0, NeuropixelsV1VariantRegistry.Np1110ChannelGroupCount)
                .SelectMany(NeuropixelsV1VariantRegistry.Np1110ChannelGroupChannels)
                .ToList();

            Assert.Equal(NeuropixelsV1.ChannelCount, allChannels.Count);
            Assert.Equal(NeuropixelsV1.ChannelCount, allChannels.Distinct().Count());
            Assert.All(allChannels, ch => Assert.InRange(ch, 0, NeuropixelsV1.ChannelCount - 1));
        }

        [Fact]
        public void Np1110GroupBankRegisterIndex_HasOneEntryPerChannelGroupBankPair()
        {
            Assert.Equal(
                NeuropixelsV1VariantRegistry.Np1110ChannelGroupCount * NeuropixelsV1VariantRegistry.Np1110BanksPerChannelGroup,
                NeuropixelsV1VariantRegistry.Np1110GroupBankRegisterIndex.Length);
        }

        // Every (channel group, bank) pair must land on a distinct shift-register bit.
        [Fact]
        public void Np1110GroupBankRegisterIndex_ProducesDistinctBitIndicesForEveryPair()
        {
            var layout = NeuropixelsV1.MakeShankRegisterLayout(Variant.ShankRegisterElectrodeCount);

            var bitIndices = NeuropixelsV1VariantRegistry.Np1110GroupBankRegisterIndex
                .Select(v => layout.GetElectrodeBitIndex(v))
                .ToList();

            Assert.Equal(bitIndices.Count, bitIndices.Distinct().Count());
            Assert.All(bitIndices, bit => Assert.InRange(bit, 0, layout.RegisterBits - 1));
        }

        // Spot checks against the labels of the 392-bit shift register map: bit 197 is "Group_0",
        // bit 193 is "Group_3", bit 198 is "Group_2" and bit 194 is "Group_1". Each label's number is
        // the Np1110GroupBankRegisterIndex value for that (channel group, bank) pair, not a channel
        // number.
        [Theory]
        [InlineData(0, 0, 197)]  // channel group 0, bank 0 -> lookup value 0 -> "Group_0"
        [InlineData(1, 0, 193)]  // channel group 1, bank 0 -> lookup value 3 -> "Group_3"
        [InlineData(2, 0, 198)]  // channel group 2, bank 0 -> lookup value 2 -> "Group_2"
        [InlineData(3, 0, 194)]  // channel group 3, bank 0 -> lookup value 1 -> "Group_1"
        public void Np1110GroupBankRegisterIndex_MatchesConfirmedShiftRegisterLabels(int channelGroup, int bank, int expectedBitIndex)
        {
            var layout = NeuropixelsV1.MakeShankRegisterLayout(Variant.ShankRegisterElectrodeCount);

            int lookupIndex = NeuropixelsV1VariantRegistry.Np1110GroupBankRegisterIndex[
                channelGroup * NeuropixelsV1VariantRegistry.Np1110BanksPerChannelGroup + bank];

            Assert.Equal(expectedBitIndex, layout.GetElectrodeBitIndex(lookupIndex));
        }

        [Fact]
        public void Construction_DefaultsToBankZeroForEveryChannelGroup_CoveringAllChannelsExactlyOnce()
        {
            var probeGroup = Np1110ProbeGroup();

            Assert.Equal(NeuropixelsV1.ChannelCount, probeGroup.ChannelMap.Count);
            foreach (var kvp in probeGroup.ChannelMap)
            {
                Assert.InRange(kvp.Value, 0, NeuropixelsV1.ChannelCount - 1); // contact within bank 0's window
                Assert.Equal(kvp.Key, probeGroup.GetChannel(kvp.Value));
            }
        }

        [Fact]
        public void ColumnPattern_DefaultsToAll()
        {
            Assert.Equal(NeuropixelsV1ColumnPattern.All, Np1110ProbeGroup().ColumnPattern);
        }

        [Fact]
        public void SelectElectrodeGroup_SingleBank_MovesOnlyThatChannelGroup()
        {
            var probeGroup = Np1110ProbeGroup();
            probeGroup.SelectElectrodeGroup(0, 4);

            foreach (var channel in NeuropixelsV1VariantRegistry.Np1110ChannelGroupChannels(0))
            {
                Assert.True(probeGroup.ChannelMap.TryGetValue(channel, out var contact));
                Assert.InRange(contact, 4 * NeuropixelsV1.ChannelCount, 5 * NeuropixelsV1.ChannelCount - 1);
            }

            // Every other channel group is untouched, still on its default bank 0.
            foreach (var channel in NeuropixelsV1VariantRegistry.Np1110ChannelGroupChannels(1))
            {
                Assert.True(probeGroup.ChannelMap.TryGetValue(channel, out var contact));
                Assert.InRange(contact, 0, NeuropixelsV1.ChannelCount - 1);
            }
        }

        [Fact]
        public void SelectElectrodeGroup_TwoBanks_ThrowsUnderAllColumnPattern()
        {
            var probeGroup = Np1110ProbeGroup();
            Assert.Throws<ArgumentException>(() => probeGroup.SelectElectrodeGroup(0, 0, 4));
        }

        // Banks 0 and 2 of channel group 0 have the same orientation, so under Outer they drive the same 8
        // channels.
        [Fact]
        public void SelectElectrodeGroup_TwoSameOrientationBanks_ThrowsEvenUnderOuter()
        {
            var probeGroup = Np1110ProbeGroup();
            probeGroup.ColumnPattern = NeuropixelsV1ColumnPattern.Outer;
            Assert.Throws<ArgumentException>(() => probeGroup.SelectElectrodeGroup(0, 0, 2));
        }

        // Bank 0 and bank 4 (row-crossed) of channel group 0 drive different halves of the group under
        // Outer, so together they cover all 16 of its channels.
        [Fact]
        public void SelectElectrodeGroup_TwoComplementaryBanks_SucceedsUnderOuterAndCoversAllChannels()
        {
            var probeGroup = Np1110ProbeGroup();
            probeGroup.ColumnPattern = NeuropixelsV1ColumnPattern.Outer;
            probeGroup.SelectElectrodeGroup(0, 0, 4);

            foreach (var channel in NeuropixelsV1VariantRegistry.Np1110ChannelGroupChannels(0))
                Assert.True(probeGroup.ChannelMap.ContainsKey(channel));
        }

        [Fact]
        public void ColumnPattern_SwitchingToAll_ThrowsIfAChannelGroupHasTwoBanksSelected()
        {
            var probeGroup = Np1110ProbeGroup();
            probeGroup.ColumnPattern = NeuropixelsV1ColumnPattern.Outer;
            probeGroup.SelectElectrodeGroup(0, 0, 4);

            Assert.Throws<InvalidOperationException>(() => probeGroup.ColumnPattern = NeuropixelsV1ColumnPattern.All);
            Assert.Equal(NeuropixelsV1ColumnPattern.Outer, probeGroup.ColumnPattern);
        }

        [Fact]
        public void SelectElectrodeGroup_RejectsOutOfRangeChannelGroupAndBank()
        {
            var probeGroup = Np1110ProbeGroup();
            Assert.Throws<ArgumentOutOfRangeException>(() => probeGroup.SelectElectrodeGroup(-1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => probeGroup.SelectElectrodeGroup(24, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => probeGroup.SelectElectrodeGroup(0, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => probeGroup.SelectElectrodeGroup(0, 16));
        }

        [Fact]
        public void SelectElectrodeGroup_RejectsMoreThanTwoBanks()
        {
            var probeGroup = Np1110ProbeGroup();
            Assert.Throws<ArgumentException>(() => probeGroup.SelectElectrodeGroup(0, 0, 1, 2));
        }

        [Fact]
        public void SelectBank_FromDefaultConfiguration_CoversEveryChannelInThatBank()
        {
            var probeGroup = Np1110ProbeGroup();

            probeGroup.SelectBank(7);

            Assert.Equal(NeuropixelsV1.ChannelCount, probeGroup.ChannelMap.Count);
            foreach (var kvp in probeGroup.ChannelMap)
                Assert.Equal(7, NeuropixelsV1ProbeGroup.GetBank(kvp.Value));
        }

        // SelectBank selects a complete bank and resets ColumnPattern to All, even from a two-bank selection
        // under Outer.
        [Fact]
        public void SelectBank_ProducesAFullyPopulatedBankRegardlessOfPriorColumnPatternOrZigZagSelection()
        {
            var probeGroup = Np1110ProbeGroup();
            probeGroup.ColumnPattern = NeuropixelsV1ColumnPattern.Outer;
            probeGroup.SelectElectrodeGroup(0, 0, 4);

            probeGroup.SelectBank(2);

            Assert.Equal(NeuropixelsV1ColumnPattern.All, probeGroup.ColumnPattern);
            Assert.Equal(NeuropixelsV1.ChannelCount, probeGroup.ChannelMap.Count);
            foreach (var kvp in probeGroup.ChannelMap)
            {
                Assert.Equal(2, NeuropixelsV1ProbeGroup.GetBank(kvp.Value));
                Assert.Equal(kvp.Key, probeGroup.GetChannel(kvp.Value));
            }
        }

        // At offset 0, each channel group gets the bank in the preset's RelativeBanks under All, and that
        // bank and the bank 4 above it under Inner or Outer.
        [Theory]
        [MemberData(nameof(AllPatterns))]
        public void SelectPreset_AtZeroOffset_ReproducesEveryChannelGroupsRelativeBank(string name)
        {
            var pattern = Preset(name);
            var probeGroup = Np1110ProbeGroup();

            probeGroup.SelectPreset(pattern, 0);

            Assert.Equal(pattern.RequiredColumnPattern, probeGroup.ColumnPattern);
            for (int channelGroup = 0; channelGroup < NeuropixelsV1VariantRegistry.Np1110ChannelGroupCount; channelGroup++)
            {
                int relative = pattern.RelativeBanks[channelGroup];
                var expected = pattern.RequiredColumnPattern == NeuropixelsV1ColumnPattern.All
                    ? new[] { relative }
                    : new[] { relative, relative + 4 };
                Assert.Equal(expected, probeGroup.GetSelectedBanks(channelGroup).OrderBy(b => b));
            }
        }

        // NB: Presets are passed by name because NeuropixelsV1Preset is internal and cannot appear in the
        // signature of a public test method.
        static NeuropixelsV1Preset Preset(string name) =>
            NeuropixelsV1VariantRegistry.Np1110Presets.Single(p => p.DisplayName == name);

        public static IEnumerable<object[]> AllPatterns() =>
            NeuropixelsV1VariantRegistry.Np1110Presets.Select(p => new object[] { p.DisplayName });

        [Fact]
        public void SelectPreset_OffsetAboveMax_ClampsRatherThanThrowing()
        {
            var probeGroup = Np1110ProbeGroup();
            var pattern = Preset("Linear (columns 0 & 7)");
            int maxOffset = probeGroup.MaxOffset(pattern);

            probeGroup.SelectPreset(pattern, maxOffset + 100);

            for (int channelGroup = 0; channelGroup < NeuropixelsV1VariantRegistry.Np1110ChannelGroupCount; channelGroup++)
            {
                int expectedBase = maxOffset + pattern.RelativeBanks[channelGroup];
                Assert.Equal(new[] { expectedBase, expectedBase + 4 }, probeGroup.GetSelectedBanks(channelGroup).OrderBy(b => b));
            }
        }

        [Fact]
        public void SelectPreset_None_LeavesChannelMapUnchanged()
        {
            var probeGroup = Np1110ProbeGroup();
            probeGroup.SelectBank(3);
            var before = new SortedDictionary<int, int>(probeGroup.ChannelMap.ToDictionary(kvp => kvp.Key, kvp => kvp.Value));

            probeGroup.SelectPreset(NeuropixelsV1Preset.None, 5);

            var after = new SortedDictionary<int, int>(probeGroup.ChannelMap.ToDictionary(kvp => kvp.Key, kvp => kvp.Value));
            Assert.Equal(before, after);
        }

        [Fact]
        public void SelectPreset_Full_MatchesSelectBankForTheSameBank()
        {
            var viaPattern = Np1110ProbeGroup();
            var fullPattern = Preset("Full");
            viaPattern.SelectPreset(fullPattern, 6);

            var viaSelectBank = Np1110ProbeGroup();
            viaSelectBank.SelectBank(6);

            Assert.Equal(
                new SortedDictionary<int, int>(viaSelectBank.ChannelMap.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)),
                new SortedDictionary<int, int>(viaPattern.ChannelMap.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)));
        }

        // The column a channel group's contacts land on depends on its bank modulo the preset's number of
        // distinct relative banks (D = 4 here), so a group can only move by D banks. Advancing the offset
        // by one moves the shallowest phase (channelGroup % 4) by D, which shifts the whole window of banks
        // down by one. The expected banks were checked against probe interface files built by hand for
        // offsets 0, 1 and 2.
        [Theory]
        [InlineData(0, 0, 1, 5)]
        [InlineData(0, 1, 3, 7)]
        [InlineData(0, 2, 0, 4)]
        [InlineData(0, 3, 2, 6)]
        [InlineData(1, 0, 1, 5)]
        [InlineData(1, 1, 3, 7)]
        [InlineData(1, 2, 4, 8)]
        [InlineData(1, 3, 2, 6)]
        [InlineData(2, 0, 5, 9)]
        [InlineData(2, 1, 3, 7)]
        [InlineData(2, 2, 4, 8)]
        [InlineData(2, 3, 2, 6)]
        public void SelectPreset_LinearColumns34_AdvancesOnlyTheShallowestPhaseByFourBanksPerOffsetStep(
            int offset, int phase, int expectedBank1, int expectedBank2)
        {
            var probeGroup = Np1110ProbeGroup();
            var pattern = Preset("Linear (columns 3 & 4)");

            probeGroup.SelectPreset(pattern, offset);

            for (int channelGroup = phase; channelGroup < NeuropixelsV1VariantRegistry.Np1110ChannelGroupCount; channelGroup += 4)
                Assert.Equal(
                    new[] { expectedBank1, expectedBank2 },
                    probeGroup.GetSelectedBanks(channelGroup).OrderBy(b => b));
        }

        // For every preset other than Full, the banks selected across all channel groups form a window of
        // fixed width, and each step of the offset moves that window by exactly one bank.
        [Theory]
        [MemberData(nameof(NonFullPatterns))]
        public void SelectPreset_EveryLinearPreset_ShiftsTotalBankWindowByExactlyOnePerOffsetStep(string name)
        {
            var pattern = Preset(name);
            var probeGroup = Np1110ProbeGroup();
            int maxOffset = probeGroup.MaxOffset(pattern);
            int expectedWidth = pattern.RelativeBanks.Max()
                + (pattern.RequiredColumnPattern != NeuropixelsV1ColumnPattern.All ? 4 : 0) + 1;

            int? previousMin = null;
            for (int offset = 0; offset <= maxOffset; offset++)
            {
                probeGroup.SelectPreset(pattern, offset);
                var allBanks = Enumerable.Range(0, NeuropixelsV1VariantRegistry.Np1110ChannelGroupCount)
                    .SelectMany(probeGroup.GetSelectedBanks)
                    .ToList();
                int min = allBanks.Min();
                int max = allBanks.Max();

                Assert.Equal(expectedWidth, max - min + 1);
                if (previousMin.HasValue)
                    Assert.Equal(previousMin.Value + 1, min);
                previousMin = min;
            }
        }

        public static IEnumerable<object[]> NonFullPatterns() =>
            NeuropixelsV1VariantRegistry.Np1110Presets.Where(p => p.DisplayName != "Full").Select(p => new object[] { p.DisplayName });

        [Fact]
        public void MakeShankBits_DefaultConfiguration_SetsExactlyOneBitPerChannelGroupPlusReferenceAndColumnBits()
        {
            var probeGroup = Np1110ProbeGroup();
            var configuration = new NeuropixelsV1ProbeConfiguration(); // Reference defaults to External

            var shankBits = NeuropixelsV1.MakeShankBits(configuration, probeGroup);
            var layout = NeuropixelsV1.MakeShankRegisterLayout(probeGroup.Variant.ShankRegisterElectrodeCount);

            var expectedBits = new HashSet<int>();
            for (int channelGroup = 0; channelGroup < NeuropixelsV1VariantRegistry.Np1110ChannelGroupCount; channelGroup++)
            {
                int lookupIndex = NeuropixelsV1VariantRegistry.Np1110GroupBankRegisterIndex[
                    channelGroup * NeuropixelsV1VariantRegistry.Np1110BanksPerChannelGroup + 0];
                expectedBits.Add(layout.GetElectrodeBitIndex(lookupIndex));
            }
            expectedBits.Add(layout.Ext1);
            expectedBits.Add(layout.Ext2);
            expectedBits.Add(layout.RegisterBits - 2); // EN_A, ColumnPattern.All -> true
            expectedBits.Add(layout.RegisterBits - 1); // EN_B, ColumnPattern.All -> true

            for (int bit = 0; bit < layout.RegisterBits; bit++)
                Assert.Equal(expectedBits.Contains(bit), shankBits[bit]);
        }

        [Fact]
        public void MakeShankBits_ReflectsTheSelectedBankForEachChannelGroup()
        {
            var probeGroup = Np1110ProbeGroup();
            probeGroup.SelectElectrodeGroup(0, 4);

            var shankBits = NeuropixelsV1.MakeShankBits(new NeuropixelsV1ProbeConfiguration(), probeGroup);
            var layout = NeuropixelsV1.MakeShankRegisterLayout(probeGroup.Variant.ShankRegisterElectrodeCount);

            int bank0Bit = layout.GetElectrodeBitIndex(NeuropixelsV1VariantRegistry.Np1110GroupBankRegisterIndex[0 * 16 + 0]);
            int bank4Bit = layout.GetElectrodeBitIndex(NeuropixelsV1VariantRegistry.Np1110GroupBankRegisterIndex[0 * 16 + 4]);

            Assert.False(shankBits[bank0Bit]);
            Assert.True(shankBits[bank4Bit]);
        }

        [Theory]
        [InlineData(NeuropixelsV1ColumnPattern.All, true, true)]
        [InlineData(NeuropixelsV1ColumnPattern.Inner, true, false)]
        [InlineData(NeuropixelsV1ColumnPattern.Outer, false, true)]
        public void MakeShankBits_SetsEnAEnBAccordingToColumnPattern(NeuropixelsV1ColumnPattern pattern, bool expectedEnA, bool expectedEnB)
        {
            var probeGroup = Np1110ProbeGroup();
            probeGroup.ColumnPattern = pattern;

            var shankBits = NeuropixelsV1.MakeShankBits(new NeuropixelsV1ProbeConfiguration(), probeGroup);
            var layout = NeuropixelsV1.MakeShankRegisterLayout(probeGroup.Variant.ShankRegisterElectrodeCount);

            Assert.Equal(expectedEnA, shankBits[layout.RegisterBits - 2]);
            Assert.Equal(expectedEnB, shankBits[layout.RegisterBits - 1]);
        }

        // The probe interface format has no field for the selected banks or ColumnPattern, so they must be
        // rebuilt from the reloaded channel map. If they were not, MakeShankBits would select nothing.
        static NeuropixelsNP1110ProbeGroup RoundTrip(NeuropixelsNP1110ProbeGroup probeGroup) =>
            Newtonsoft.Json.JsonConvert.DeserializeObject<NeuropixelsNP1110ProbeGroup>(
                Newtonsoft.Json.JsonConvert.SerializeObject(probeGroup));

        [Fact]
        public void SaveReload_RestoresSelectedBanksForEveryChannelGroup()
        {
            var original = Np1110ProbeGroup(); // default: every group on bank 0
            original.SelectElectrodeGroup(5, 3);

            var reloaded = RoundTrip(original);

            for (int g = 0; g < NeuropixelsV1VariantRegistry.Np1110ChannelGroupCount; g++)
            {
                var expected = original.GetSelectedBanks(g);
                var actual = reloaded.GetSelectedBanks(g);
                Assert.Equal(new SortedSet<int>(expected), new SortedSet<int>(actual));
            }
        }

        [Fact]
        public void SaveReload_RestoresTwoBankZigZagSelection()
        {
            var original = Np1110ProbeGroup();
            original.ColumnPattern = NeuropixelsV1ColumnPattern.Outer;
            original.SelectElectrodeGroup(0, 0, 4);

            var reloaded = RoundTrip(original);

            Assert.Equal(NeuropixelsV1ColumnPattern.Outer, reloaded.ColumnPattern);
            Assert.Equal(new SortedSet<int> { 0, 4 }, new SortedSet<int>(reloaded.GetSelectedBanks(0)));
        }

        [Theory]
        [InlineData(NeuropixelsV1ColumnPattern.All)]
        [InlineData(NeuropixelsV1ColumnPattern.Inner)]
        [InlineData(NeuropixelsV1ColumnPattern.Outer)]
        public void SaveReload_RestoresColumnPattern(NeuropixelsV1ColumnPattern pattern)
        {
            var original = Np1110ProbeGroup();
            original.ColumnPattern = pattern;

            var reloaded = RoundTrip(original);

            Assert.Equal(pattern, reloaded.ColumnPattern);
        }

        [Fact]
        public void SaveReload_RestoresPinnedAnnotationConsistentlyWithChannelMap()
        {
            // NB: The dialog saves and restores the "pinned" contact annotation, which must agree with the
            // reloaded channel map.
            var original = Np1110ProbeGroup();
            var pinned = new bool[original.NumberOfContacts];
            foreach (var kvp in original.ChannelMap) // channel -> contact
                pinned[kvp.Value] = true;
            original.Probe.SetContactAnnotation("pinned", pinned);

            var reloaded = RoundTrip(original);

            Assert.Equal(original.ChannelMap.Count, reloaded.ChannelMap.Count);
            var reloadedPinned = reloaded.Probe.GetContactAnnotation<bool>("pinned");
            foreach (var kvp in reloaded.ChannelMap)
                Assert.True(reloadedPinned[kvp.Value]);
        }

        [Fact]
        public void CopyConstructor_PreservesSelectedBanksAndColumnPattern()
        {
            var original = Np1110ProbeGroup();
            original.ColumnPattern = NeuropixelsV1ColumnPattern.Outer;
            original.SelectElectrodeGroup(0, 0, 4);
            original.SelectElectrodeGroup(7, 2);

            var copy = new NeuropixelsNP1110ProbeGroup(original);

            Assert.Equal(NeuropixelsV1ColumnPattern.Outer, copy.ColumnPattern);
            Assert.Equal(new SortedSet<int> { 0, 4 }, new SortedSet<int>(copy.GetSelectedBanks(0)));
            Assert.Equal(new SortedSet<int> { 2 }, new SortedSet<int>(copy.GetSelectedBanks(7)));
        }
    }
}
