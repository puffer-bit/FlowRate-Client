-- Voice and video messages and videos in the chat start at 67%: a volume nobody moved yet, still the full one,
-- takes it as well
UPDATE AudioSettings SET ChatAudioVolume = 0.67 WHERE ChatAudioVolume = 1.0;
UPDATE AudioSettings SET ChatVideoVolume = 0.67 WHERE ChatVideoVolume = 1.0;
