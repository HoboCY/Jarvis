export type DelegateObservation = {
  delegateToolAdvertised: 0 | 1 | "unavailable";
  delegateTextResponseCount: number;
  delegateToolResponseCount: number;
  delegateSdkCallCount: number;
};

export function classifyDelegateResponse(output: unknown): "delegate" | "text" | undefined {
  if (!Array.isArray(output) || output.length === 0) return undefined;
  if (output.some(item => item?.type === "function_call" && item.name === "delegate_task")) return "delegate";
  if (output.every(item => item?.type === "message" && Array.isArray(item.content) && item.content.length > 0
    && item.content.every((part: { type?: string } | null) => part?.type === "output_text" || part?.type === "text"))) {
    return "text";
  }
  return undefined;
}

type RemoteReceiver = { track: { kind: string; readyState: string } };
type ObservablePeerConnection = {
  connectionState: RTCPeerConnectionState;
  getReceivers: () => readonly RemoteReceiver[];
};

/** Uses the public WebRTC receiver surface; track IDs, SDP, and media are never inspected. */
export function projectPhase9bRealtimeConnection(
  realtimeSessionId: string,
  connection: ObservablePeerConnection | undefined
): {
  realtimeSessionId: string;
  peerConnectionState: RTCPeerConnectionState;
  remoteAudioTrackCount: number;
  liveRemoteAudioTrackCount: number;
} | undefined {
  if (connection === undefined) {
    return undefined;
  }
  const tracks = connection.getReceivers().map(receiver => receiver.track).filter(track => track.kind === "audio");
  return {
    realtimeSessionId,
    peerConnectionState: connection.connectionState,
    remoteAudioTrackCount: tracks.length,
    liveRemoteAudioTrackCount: tracks.filter(track => track.readyState === "live").length
  };
}
