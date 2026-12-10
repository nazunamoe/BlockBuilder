import { useValue } from "cs2/api";
import { FloatingButton } from "cs2/ui";
import { actions, parseState, stateBinding } from "mods/bindings";
import icon from "images/block-builder.svg";

// Own multi-colour icon (zone colours around a road cross); not tinted, so the colours show.
export const BuilderButton = () => {
    const state = parseState(useValue(stateBinding));
    return <FloatingButton src={icon} tinted={false} selected={state.active} tooltipLabel="Block Builder" onSelect={actions.toggle} />;
};
