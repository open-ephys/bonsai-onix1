using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    public class NeuropixelsV1Tests
    {
        // The internal reference electrode is at contact 191 of every bank (191, 575 and 959), and is never
        // connected to a channel. All three contacts are odd, so their bit index is 482 - contactIndex / 2.
        [Theory]
        [InlineData(0, 191, 387)]
        [InlineData(1, 575, 195)]
        [InlineData(2, 959, 3)]
        public void MakeShankBits_SkipsInternalReferenceContactForEveryBank(
            int bankIndex, int referenceContact, int referenceBitIndex)
        {
            var probeGroup = TestFixtures.StandardNp1();
            probeGroup.SelectBank(bankIndex);
            var configuration = new NeuropixelsV1ProbeConfiguration();

            var shankBits = NeuropixelsV1.MakeShankBits(configuration, probeGroup);

            Assert.False(shankBits[referenceBitIndex],
                $"Bit {referenceBitIndex} (for internal reference contact {referenceContact}) should never be set.");
        }

        [Fact]
        public void MakeShankBits_StillSetsBitsForOrdinaryContactsInBankA()
        {
            var probeGroup = TestFixtures.StandardNp1();
            probeGroup.SelectBank(0);
            var configuration = new NeuropixelsV1ProbeConfiguration();

            var shankBits = NeuropixelsV1.MakeShankBits(configuration, probeGroup);

            // NB: Even contacts have bit index 485 + contactIndex / 2
            Assert.True(shankBits[580]);
            Assert.True(shankBits[581]);
        }

        // Presets and manual selection must not map an internal reference contact to a channel either,
        // since the channel would read nothing.
        [Theory]
        [InlineData(0, 191)]
        [InlineData(1, 575)]
        [InlineData(2, 959)]
        public void SelectPreset_NeverWiresInternalReferenceContact_ForBankPresets(int bankIndex, int referenceContact)
        {
            var probeGroup = TestFixtures.StandardNp1();
            var preset = probeGroup.GetPresets().Single(p => p.DisplayName == "Full");
            probeGroup.SelectPreset(preset, offset: bankIndex);

            Assert.DoesNotContain(referenceContact, probeGroup.ChannelMap.Values);
        }

        [Theory]
        [InlineData("SingleColumn")]
        [InlineData("Tetrodes")]
        public void SelectPreset_NeverWiresInternalReferenceContact_ForColumnAndTetrodePresets(string presetName)
        {
            var probeGroup = TestFixtures.StandardNp1();
            var preset = probeGroup.GetPresets().Single(p => p.DisplayName == presetName);
            probeGroup.SelectPreset(preset, offset: 0);

            Assert.DoesNotContain(575, probeGroup.ChannelMap.Values);
        }

        [Fact]
        public void EnableElectrodes_SkipsInternalReferenceContactsFromManualSelection()
        {
            var probeGroup = TestFixtures.StandardNp1();
            probeGroup.EnableElectrodes(new[] { 190, 191, 192 });

            Assert.Contains(190, probeGroup.ChannelMap.Values);
            Assert.Contains(192, probeGroup.ChannelMap.Values);
            Assert.DoesNotContain(191, probeGroup.ChannelMap.Values);
        }

        [Theory]
        [InlineData(191, true)]
        [InlineData(575, true)]
        [InlineData(959, true)]
        [InlineData(190, false)]
        [InlineData(192, false)]
        [InlineData(0, false)]
        public void IsInternalReferenceContact_MatchesOnlyTheThreePerBankSites(int contactIndex, bool expected)
        {
            Assert.Equal(expected, NeuropixelsV1.IsInternalReferenceContact(contactIndex));
        }

        // The layout is computed from the electrode count, and must give the standard probe's register
        // layout for 960 electrodes.
        [Fact]
        public void MakeShankRegisterLayout_Matches960ElectrodeLayout()
        {
            var layout = NeuropixelsV1.MakeShankRegisterLayout(960);

            Assert.Equal(968, layout.RegisterBits);
            Assert.Equal(965, layout.Ext1);
            Assert.Equal(2, layout.Ext2);
            Assert.Equal(484, layout.Tip1);
            Assert.Equal(483, layout.Tip2);

            // NB: Odd contacts have bit index 482 - contactIndex / 2, even contacts 485 + contactIndex / 2
            Assert.Equal(387, layout.GetElectrodeBitIndex(191));
            Assert.Equal(580, layout.GetElectrodeBitIndex(190));
            Assert.Equal(581, layout.GetElectrodeBitIndex(192));
        }

        // NP1030 has 4416 electrodes. With H = 4416 / 2 = 2208, odd contacts have bit index
        // H + 2 - contactIndex / 2 and even contacts H + 5 + contactIndex / 2.
        [Fact]
        public void MakeShankRegisterLayout_MatchesNP1030Formula()
        {
            var layout = NeuropixelsV1.MakeShankRegisterLayout(4416);

            Assert.Equal(4424, layout.RegisterBits);
            Assert.Equal(2115, layout.GetElectrodeBitIndex(191));
            Assert.Equal(2308, layout.GetElectrodeBitIndex(190));
            Assert.Equal(2309, layout.GetElectrodeBitIndex(192));
        }

        // NB: Ext1, Ext2, Tip1 and Tip2 have not been checked against a register map for these electrode
        // counts, so this only checks that every bit is in range and used once.
        [Theory]
        [InlineData(2496)]
        [InlineData(4416)]
        public void MakeShankRegisterLayout_IsInternallyConsistent_ForNhpActiveElectrodeCounts(int electrodeCount)
        {
            var layout = NeuropixelsV1.MakeShankRegisterLayout(electrodeCount);

            Assert.Equal(electrodeCount + 8, layout.RegisterBits);

            var usedBits = new HashSet<int> { layout.Ext1, layout.Ext2, layout.Tip1, layout.Tip2 };
            Assert.Equal(4, usedBits.Count);
            foreach (var bit in usedBits)
                Assert.InRange(bit, 0, layout.RegisterBits - 1);

            for (int contactIndex = 0; contactIndex < electrodeCount; contactIndex++)
            {
                int bit = layout.GetElectrodeBitIndex(contactIndex);
                Assert.InRange(bit, 0, layout.RegisterBits - 1);
                Assert.True(usedBits.Add(bit), $"Bit {bit} (contact {contactIndex}) collides with another contact or reference bit.");
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void GetPresets_FullAtOffsetMatchesSelectBank_ForStandardThreeBankProbe(int bankIndex)
        {
            var viaSelectBank = TestFixtures.StandardNp1();
            viaSelectBank.SelectBank(bankIndex);

            var viaPreset = TestFixtures.StandardNp1();
            var preset = viaPreset.GetPresets().Single(p => p.DisplayName == "Full");
            viaPreset.SelectPreset(preset, offset: bankIndex);

            Assert.Equal(
                new SortedSet<int>(viaSelectBank.ChannelMap.Values),
                new SortedSet<int>(viaPreset.ChannelMap.Values));
        }

        [Fact]
        public void GetPresets_NoneLeavesChannelMapUnchanged()
        {
            var probeGroup = TestFixtures.StandardNp1();
            probeGroup.SelectBank(1);
            var beforeNone = new SortedSet<int>(probeGroup.ChannelMap.Values);

            probeGroup.SelectPreset(NeuropixelsV1Preset.None, offset: 0);

            Assert.Equal(beforeNone, new SortedSet<int>(probeGroup.ChannelMap.Values));
        }

        [Fact]
        public void GetPresets_StandardProbe_HasFullPlusColumnAndTetrodePresets()
        {
            var probeGroup = TestFixtures.StandardNp1();
            var presets = probeGroup.GetPresets();

            Assert.Equal(NeuropixelsV1Preset.None, presets[0]);
            Assert.Equal(new[] { "None", "Full", "SingleColumn", "Tetrodes" },
                presets.Select(p => p.DisplayName));
        }

        // A channel's column (the parity of its contact) is the same in every bank, but whether it is below
        // or above channel 192 is a second split fixed by the channel mapping. Advancing the offset by one
        // moves only the (relative bank, half) pair that is least advanced, rather than every channel. The
        // expected contacts come from SelectBank, not from bank * 384 + channel, because the last bank of
        // this probe is right-aligned (see Neuropixels.BankWindowStart).
        [Theory]
        [InlineData(0, 2)]      // even, channel < 192: moves from bank 0 to bank 2
        [InlineData(190, 2)]
        [InlineData(1, 1)]      // odd, channel < 192: unchanged
        [InlineData(189, 1)]
        [InlineData(192, 0)]    // even, channel >= 192: unchanged
        [InlineData(382, 0)]
        [InlineData(193, 1)]    // odd, channel >= 192: unchanged
        [InlineData(383, 1)]
        public void SelectPreset_SingleColumnAtOffsetOne_LeapfrogsOnlyTheLeastAdvancedHalf(int channel, int expectedBank)
        {
            var probeGroup = TestFixtures.StandardNp1();
            var preset = probeGroup.GetPresets().Single(p => p.DisplayName == "SingleColumn");
            probeGroup.SelectPreset(preset, offset: 1);

            var expected = TestFixtures.StandardNp1();
            expected.SelectBank(expectedBank);

            Assert.True(probeGroup.ChannelMap.TryGetValue(channel, out var actualContact));
            Assert.True(expected.ChannelMap.TryGetValue(channel, out var expectedContact));
            Assert.Equal(expectedContact, actualContact);
        }

        [Fact]
        public void SelectPreset_SingleColumnAtOffsetOne_Channel191StillExcluded()
        {
            var probeGroup = TestFixtures.StandardNp1();
            var preset = probeGroup.GetPresets().Single(p => p.DisplayName == "SingleColumn");
            probeGroup.SelectPreset(preset, offset: 1);

            Assert.False(probeGroup.ChannelMap.ContainsKey(191));
        }

        // Tetrodes moves the same way as SingleColumn, since the split at channel 192 comes from the channel
        // mapping, not from the preset. NB: The expected banks are derived from that rule, not checked
        // against hardware.
        [Theory]
        [InlineData(0, 2)]      // relative bank 0, channel < 192: moves from bank 0 to bank 2
        [InlineData(3, 2)]
        [InlineData(4, 1)]      // relative bank 1, channel < 192: unchanged
        [InlineData(7, 1)]
        [InlineData(192, 0)]    // relative bank 0, channel >= 192: unchanged
        [InlineData(195, 0)]
        [InlineData(196, 1)]    // relative bank 1, channel >= 192: unchanged
        [InlineData(383, 1)]
        public void SelectPreset_TetrodesAtOffsetOne_LeapfrogsOnlyTheLeastAdvancedHalf(int channel, int expectedBank)
        {
            var probeGroup = TestFixtures.StandardNp1();
            var preset = probeGroup.GetPresets().Single(p => p.DisplayName == "Tetrodes");
            probeGroup.SelectPreset(preset, offset: 1);

            var expected = TestFixtures.StandardNp1();
            expected.SelectBank(expectedBank);

            Assert.True(probeGroup.ChannelMap.TryGetValue(channel, out var actualContact));
            Assert.True(expected.ChannelMap.TryGetValue(channel, out var expectedContact));
            Assert.Equal(expectedContact, actualContact);
        }

        // The two-column probes (NP1032, NP1033, NP1040-NP1042, NP1050 and NP1051) have no probe interface
        // file to test with, but their "SingleColumn (Option 1)" and "(Option 2)" presets only depend on
        // RelativeBanks and UnitsPerBank = 1, which work the same on NP1000. This applies a preset of the
        // same shape to NP1000.
        [Fact]
        public void SelectPreset_UnitsPerBankOne_LeapfrogsTheShallowerColumnParityByAFullBank()
        {
            var option1 = new NeuropixelsV1Preset(
                "Option 1", Enumerable.Range(0, NeuropixelsV1.ChannelCount).Select(c => c % 2).ToArray(), null);

            var probeGroup = TestFixtures.StandardNp1();
            Assert.Equal(1, probeGroup.MaxOffset(option1)); // NB: 3 banks - 2 distinct relative banks

            probeGroup.SelectPreset(option1, offset: 1);

            var bank1 = TestFixtures.StandardNp1();
            bank1.SelectBank(1);
            var bank2 = TestFixtures.StandardNp1();
            bank2.SelectBank(2);

            foreach (var kvp in probeGroup.ChannelMap)
            {
                var expectedBank = kvp.Key % 2 == 0 ? bank2 : bank1; // NB: even channels move from 0 to 2, odd stay at 1
                Assert.True(expectedBank.ChannelMap.TryGetValue(kvp.Key, out var expectedContact));
                Assert.Equal(expectedContact, kvp.Value);
            }
        }

        [Fact]
        public void SelectPreset_OffsetAboveMax_ClampsRatherThanThrowing()
        {
            var preset = TestFixtures.StandardNp1().GetPresets().Single(p => p.DisplayName == "SingleColumn");
            int maxOffset = TestFixtures.StandardNp1().MaxOffset(preset);

            var viaClamp = TestFixtures.StandardNp1();
            viaClamp.SelectPreset(preset, offset: maxOffset + 100);

            var viaMax = TestFixtures.StandardNp1();
            viaMax.SelectPreset(preset, offset: maxOffset);

            Assert.Equal(
                new SortedDictionary<int, int>(viaMax.ChannelMap.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)),
                new SortedDictionary<int, int>(viaClamp.ChannelMap.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)));
        }

        [Fact]
        public void SelectBank_ThrowsOutOfRangeForStandardThreeBankProbe()
        {
            var probeGroup = TestFixtures.StandardNp1();
            Assert.Throws<ArgumentOutOfRangeException>(() => probeGroup.SelectBank(3));
            Assert.Throws<ArgumentOutOfRangeException>(() => probeGroup.SelectBank(-1));
        }

        // In frame f, ADC a samples channel (a / 2) * 24 + (a % 2) + f * 2. These groups are the channels
        // that NeuropixelsV1Scale common-median-references together.
        [Fact]
        public void AdcChannelGroups_MatchesAdcToChannelMapping()
        {
            var groups = NeuropixelsV1.AdcChannelGroups();

            Assert.Equal(NeuropixelsV1.AdcCount, groups.Length);
            for (int adc = 0; adc < NeuropixelsV1.AdcCount; adc++)
                for (int frame = 0; frame < groups[adc].Length; frame++)
                    Assert.Equal((adc / 2) * 24 + (adc % 2) + frame * 2, groups[adc][frame]);
        }

        [Fact]
        public void AdcChannelGroups_PartitionsEveryChannelExactlyOnce()
        {
            var groups = NeuropixelsV1.AdcChannelGroups();
            var allChannels = groups.SelectMany(g => g).ToList();

            Assert.Equal(NeuropixelsV1.ChannelCount, allChannels.Count);
            Assert.Equal(NeuropixelsV1.ChannelCount, allChannels.Distinct().Count());
            Assert.All(allChannels, c => Assert.InRange(c, 0, NeuropixelsV1.ChannelCount - 1));
        }
    }
}
