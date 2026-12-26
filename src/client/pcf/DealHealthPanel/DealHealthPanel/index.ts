import {IInputs,IOutputs} from "./generated/ManifestTypes";
import * as React from "react";
import { DealHealthView } from "./DealHealthView";
import { readPanelInputs } from "./pcfInput";
import { MinuteClock } from "./minuteClock";


export class DealHealthPanel implements
    ComponentFramework.ReactControl<IInputs, IOutputs> {

    private readonly clock = new MinuteClock();

    public init(): void {
        this.clock.start();
    }

    public updateView(context: ComponentFramework.Context<IInputs>): React.ReactElement {

        const panelInputs = readPanelInputs(
            context.parameters
        );

        return React.createElement(
            DealHealthView,
            {
                ...panelInputs,
                subscribeClock: this.clock.subscribe
            }
        );
    }

    public getOutputs(): IOutputs {
        return {};
    }

    public destroy(): void {
        this.clock.stop();
    }
}