
import { IInputs, IOutputs } from "./generated/ManifestTypes";
import * as React from "react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";
import { DealHealthView } from "./DealHealthView";
import { readPanelInputs } from "./pcfInput";
import { MinuteClock } from "./minuteClock";

export class DealHealthPanel implements
    ComponentFramework.ReactControl<IInputs, IOutputs> {

    private readonly clock = new MinuteClock();

    public init(): void {
        this.clock.start();
    }

    public updateView(
        context: ComponentFramework.Context<IInputs>
    ): React.ReactElement {

        const panelInputs = readPanelInputs(context.parameters);

        const view = React.createElement(
            DealHealthView,
            {
                ...panelInputs,
                subscribeClock: this.clock.subscribe
            }
        );

        return context.fluentDesignLanguage?.tokenTheme
            ? view
            : React.createElement(
                FluentProvider,
                { theme: webLightTheme },
                view
            );
    }

    public getOutputs(): IOutputs {
        return {};
    }

    public destroy(): void {
        this.clock.stop();
    }
}
